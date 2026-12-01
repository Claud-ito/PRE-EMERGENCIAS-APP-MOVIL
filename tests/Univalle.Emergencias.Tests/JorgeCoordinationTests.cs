using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Univalle.Emergencias.Api.Coordination;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Api.Incidents.Development;
using Univalle.Emergencias.Api.Models;
using Univalle.Emergencias.Api.Notifications;
using Univalle.Emergencias.Api.Services;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Notifications;
using Univalle.Emergencias.Contracts.Turns;
using Univalle.Emergencias.Tests.Incidents;
using Xunit;
using Xunit.Abstractions;

namespace Univalle.Emergencias.Tests;

public sealed class JorgeCoordinationTests(ITestOutputHelper output)
{
    private readonly Guid coordinator = Guid.NewGuid();
    private readonly Guid leader = Guid.NewGuid();
    private readonly BrigadeClock clock = new();

    private sealed class Lookup(Guid id) : IBrigadeLeaderLookup
    {
        public Task<ModuleLeader?> GetCurrentLeaderAsync(Guid module, DateTimeOffset instant, CancellationToken ct) =>
            Task.FromResult<ModuleLeader?>(new(id, Guid.NewGuid(), module, []));
    }

    private sealed class Identity(Guid id) : IIdentityContext
    {
        public Task<AuthenticatedUser?> GetCurrentAsync(CancellationToken ct) =>
            Task.FromResult<AuthenticatedUser?>(new(id, true, UserRole.SySO, RolePermissions.For(UserRole.SySO)));
    }

    private CalloutService Calls(AppDbContext db) => new(db, new Lookup(leader),
        new PersistentNotificationSender(db, clock), clock, new EfAuditTrail(db, clock));

    private CoordinationController Controller(AppDbContext db, Guid actor)
    {
        var controller = new CoordinationController(db, Calls(db), clock,
            new EfAuditTrail(db, clock)) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.Items[RequirePermissionAttribute.ActorKey] =
            new AuthenticatedUser(actor, true, UserRole.SySO, RolePermissions.For(UserRole.SySO));
        return controller;
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, false)]
    public async Task ReportToInitialAlertToCallout(bool enabled, bool covered, bool manual, bool expectAuto)
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        Guid incidentId;
        await using (var db = database.NewContext())
        {
            await Controller(db, coordinator).Configure(new(enabled), default);
            var audit = new EfAuditTrail(db, clock);
            var alerts = new InitialAlertDispatcher(db, new PersistentNotificationSender(db, clock),
                clock, audit, NullLogger<InitialAlertDispatcher>.Instance, Calls(db));
            var report = new IncidentReportService(db, clock, new DevLocationCatalog(),
                new FixedTurnResolver(covered ? coordinator : null), audit, alerts, new RaceCountingLogger());
            var request = IncidentHarness.Request(DevLocationCatalog.ModuleA, DevLocationCatalog.ModuleAFloor0, Guid.NewGuid());
            var result = Assert.IsType<SubmitReportResult.Accepted>(await report.SubmitAsync(Guid.NewGuid(), request));
            incidentId = result.Response.IncidentId;
            Assert.Equal(expectAuto, await db.Callouts.AnyAsync());
            await report.SubmitAsync(Guid.NewGuid(), request with { ClientRequestId = Guid.NewGuid() });
            Assert.False(await Calls(db).RegisterAsync(incidentId, null, default));
            var initial = await db.NotificationEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Type == "incident.initial-alert");
            Assert.Equal(covered, initial is not null);
            if (initial is not null)
            {
                Assert.Equal(enabled, initial.ReadAtUtc.HasValue);
                Assert.Equal("Pending", initial.DeliveryStatus);
                var inbox = new NotificationsController(db, new Identity(coordinator), clock);
                await inbox.MarkAsRead(initial.EventId, default);
            }
            if (manual) Assert.True(await Calls(db).RegisterAsync(incidentId, coordinator, default));
        }
        // Reopening the database must preserve the immediate callout.
        await using var recovered = database.NewContext();
        Assert.False(await Calls(recovered).RegisterAsync(incidentId, null, default));
        Assert.Equal(covered ? coordinator : (Guid?)null, (await recovered.Incidents.SingleAsync()).CurrentCoordinatorUserId);
        var call = await recovered.Callouts.SingleOrDefaultAsync();
        Assert.Equal(manual || expectAuto, call != null);
        if (call != null)
        {
            Assert.Equal(leader, call.RecipientUserId);
            Assert.Equal(manual ? coordinator : (Guid?)null, call.SenderUserId);
            output.WriteLine($"{call.Channel} {call.SenderUserId?.ToString() ?? "Sistema"} -> {call.RecipientUserId} {call.OccurredAtUtc:O}");
        }
        Assert.Equal(expectAuto ? 1 : 0, await recovered.NotificationEntries.CountAsync(x => x.Type == "incident.auto"));
        Assert.Equal(manual || expectAuto ? 1 : 0,
            await recovered.AuditEntries.CountAsync(x => x.Action.StartsWith("incident.callout.")));
    }

    [Fact]
    public async Task RetriesKeepIdentityRecipientAndFirstAcknowledgements()
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        var request = new NotificationRequest(Guid.NewGuid(), Guid.NewGuid(), "incident.initial-alert", coordinator);
        await using (var db = database.NewContext())
        {
            var sender = new PersistentNotificationSender(db, clock);
            var original = await sender.RegisterAndSendAsync(request);
            clock.Now += TimeSpan.FromSeconds(1);
            Assert.Equal(original, await sender.RegisterAndSendAsync(request));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sender.RegisterAndSendAsync(request with { RecipientUserId = leader }));
            var other = new NotificationsController(db, new Identity(leader), clock);
            Assert.IsType<NotFoundResult>(await other.ConfirmDelivery(request.EventId, default));
            Assert.IsType<NotFoundResult>(await other.MarkAsRead(request.EventId, default));
        }
        await using var next = database.NewContext();
        var mine = new NotificationsController(next, new Identity(coordinator), clock);
        var delivered = clock.Now;
        Assert.IsType<NoContentResult>(await mine.ConfirmDelivery(request.EventId, default));
        clock.Now += TimeSpan.FromSeconds(1);
        await mine.ConfirmDelivery(request.EventId, default);
        await mine.MarkAsRead(request.EventId, default);
        var read = clock.Now;
        clock.Now += TimeSpan.FromHours(1);
        await mine.MarkAsRead(request.EventId, default);
        var item = await next.NotificationEntries.AsNoTracking().SingleAsync();
        Assert.Equal(delivered, item.DeliveredAtUtc);
        Assert.Equal(read, item.ReadAtUtc);
        Assert.Equal("Delivered", item.DeliveryStatus);
    }

    [Fact]
    public async Task OnlyRecipientAcceptsAndCalendarEditsDoNotTransferCommand()
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        await using var db = database.NewContext();
        var next = Guid.NewGuid();
        db.Users.Add(new UserAccount { UserId = next, Role = UserRole.Mantenimiento });
        var incident = new Incident { IncidentId = Guid.NewGuid(), CurrentCoordinatorUserId = coordinator };
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        var schedules = new ScheduleManagementService(db, new Identity(coordinator),
            new EfAuditTrail(db, clock));
        var shift = await schedules.CreateScheduleAsync(new(DayOfWeek.Monday, new(8, 0), new(16, 0)));
        await schedules.UpdateScheduleAsync(shift.WorkScheduleId, new(DayOfWeek.Monday, new(9, 0), new(17, 0)));
        await schedules.DeactivateScheduleAsync(shift.WorkScheduleId);
        Assert.Equal(coordinator, incident.CurrentCoordinatorUserId);
        Assert.IsType<NoContentResult>(await Controller(db, coordinator).Propose(incident.IncidentId, new(next), default));
        var handoff = await db.Handoffs.SingleAsync();
        Assert.Equal(coordinator, incident.CurrentCoordinatorUserId);
        Assert.IsType<NotFoundResult>(await Controller(db, leader).Accept(handoff.Id, default));
        Assert.IsType<NoContentResult>(await Controller(db, next).Accept(handoff.Id, default));
        Assert.Equal(next, (await db.Incidents.AsNoTracking().SingleAsync()).CurrentCoordinatorUserId);
        Assert.NotNull(handoff.AcceptedAtUtc);
        Assert.Contains(db.AuditEntries, x => x.Action == "schedule.create" && x.ActorUserId == coordinator);
        Assert.Contains(db.AuditEntries, x => x.Action == "schedule.update" && x.ActorUserId == coordinator);
        Assert.Contains(db.AuditEntries, x => x.Action == "schedule.deactivate" && x.ActorUserId == coordinator);
        Assert.Contains(db.AuditEntries, x => x.Action == "coordination.handoff.propose" && x.IncidentId == incident.IncidentId);
        Assert.Contains(db.AuditEntries, x => x.Action == "coordination.handoff.accept" && x.ActorUserId == next);
    }

    [Fact]
    public async Task TurningAutoOffPreservesDeadlineCapturedAtReport()
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        await using var db = database.NewContext();
        var incident = new Incident { IncidentId = Guid.NewGuid(), CurrentCoordinatorUserId = coordinator,
            InitialAlertRecipientUserId = coordinator, AutoDueAtUtc = clock.Now.UtcDateTime.AddSeconds(120) };
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        var api = Controller(db, coordinator);
        await api.Configure(new(false), default);
        await api.Configure(new(true), default);
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.True(await Calls(db).RegisterAsync(incident.IncidentId, null, default));
        Assert.Single(await db.Callouts.ToListAsync());
        Assert.Contains(db.AuditEntries, x => x.Action == "coordination.auto.disable" && x.ActorUserId == coordinator);
        Assert.Contains(db.AuditEntries, x => x.Action == "coordination.auto.enable" && x.ActorUserId == coordinator);
    }

    [Fact]
    public async Task ExceptionAppearsOnceAndRejectsOverlapWithAnotherCoordinator()
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        await using var db = database.NewContext();
        var manager = new ScheduleManagementService(db, new Identity(coordinator),
            new EfAuditTrail(db, clock));
        var monday = new DateOnly(2026, 11, 23);
        await manager.CreateScheduleAsync(new(DayOfWeek.Monday, new(8, 0), new(12, 0)));
        await manager.CreateScheduleAsync(new(DayOfWeek.Wednesday, new(8, 0), new(12, 0)));
        var special = await manager.CreateExceptionAsync(monday, true, new(12, 0), new(14, 0), null);
        var day = await manager.CalendarAsync(monday, default);
        Assert.Equal(3, day.Count);
        Assert.Equal(coordinator, day[1].CoordinatorUserId);
        Assert.Null(day[0].CoordinatorUserId);
        Assert.Null(day[2].CoordinatorUserId);
        var other = new ScheduleManagementService(db, new Identity(Guid.NewGuid()),
            new EfAuditTrail(db, clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            other.CreateExceptionAsync(monday, true, new(13, 0), new(15, 0), null));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => other.RemoveExceptionAsync(special.ScheduleExceptionId, default));
        await manager.CreateExceptionAsync(monday, false, null, null, "Ensayo", default, special.ScheduleExceptionId);
        Assert.Null(Assert.Single(await manager.CalendarAsync(monday, default)).CoordinatorUserId);
        await manager.RemoveExceptionAsync(special.ScheduleExceptionId, default);
        Assert.Equal(coordinator, (await manager.CalendarAsync(monday, default))[1].CoordinatorUserId);
        Assert.Contains(db.AuditEntries, x => x.Action == "schedule.exception.create" && x.ActorUserId == coordinator);
        Assert.Contains(db.AuditEntries, x => x.Action == "schedule.exception.update" && x.ActorUserId == coordinator);
        Assert.Contains(db.AuditEntries, x => x.Action == "schedule.exception.deactivate" && x.ActorUserId == coordinator);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CalloutsUseOfficialRostersAcrossThreeModules(bool automatic)
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        await using var db = database.NewContext();
        var modules = new List<LocationModule>();
        var brigades = new List<Brigade>();
        var officers = new List<Guid>();
        var responders = new List<Guid>();
        foreach (var code in new[] { "A", "B", "C" })
        {
            UserAccount Account(string name, UserRole role) => new() {
                UserId = Guid.NewGuid(), Role = role, Username = name, NormalizedUsername = name,
                NormalizedEmail = name + "@CAMPUS.TEST", EmailVerifiedAtUtc = clock.UtcNow };
            var officer = Account("Leader" + code, UserRole.LiderBrigada);
            var responder = Account("Member" + code, UserRole.Brigadista);
            var module = new LocationModule { ModuleId = Guid.NewGuid(), Code = code, Name = code };
            var brigade = new Brigade { BrigadeId = Guid.NewGuid(), ModuleId = module.ModuleId,
                Name = "Brigada " + code, LeaderUserId = officer.UserId };
            db.AddRange(module, brigade, officer, responder, new AuthorizedEmail { AuthorizedEmailId = Guid.NewGuid(), Email = officer.Email, Roles = "LiderBrigada",
                ModuleId = module.ModuleId, LeaderModuleCode = code, NormalizedEmail = officer.NormalizedEmail },
                new BrigadeMembership { BrigadeId = brigade.BrigadeId, UserId = responder.UserId, Specialty = "Evacuación" });
            if (automatic) db.AutoPreferences.Add(new() { CoordinatorUserId = officer.UserId, Enabled = true });
            modules.Add(module); brigades.Add(brigade); officers.Add(officer.UserId); responders.Add(responder.UserId);
        }
        var id = Guid.NewGuid();
        db.Add(new Incident { IncidentId = id, ModuleId = modules[0].ModuleId, InitialAlertRecipientUserId = coordinator,
            CurrentCoordinatorUserId = coordinator, AutoDueAtUtc = automatic ? clock.Now.UtcDateTime : null });
        await db.SaveChangesAsync();
        var lookup = new BrigadeLeaderLookup(db);
        var sender = new PersistentNotificationSender(db, clock);
        var service = new CalloutService(db, lookup, sender, clock, new EfAuditTrail(db, clock));
        Assert.False(await service.RegisterAsync(id, coordinator, default, modules[1].ModuleId));
        Assert.True(await service.RegisterAsync(id, automatic ? null : coordinator, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RegisterAsync(id, leader, default, modules[1].ModuleId));
        for (var i = 1; i < modules.Count; i++)
        {
            Assert.True(await service.RegisterAsync(id, coordinator, default, modules[i].ModuleId));
            Assert.False(await service.RegisterAsync(id, coordinator, default, modules[i].ModuleId));
        }
        var actions = new SpecialtiesController(db, lookup, sender, clock) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        for (var i = 0; i < modules.Count; i++)
        {
            var moduleId = modules[i].ModuleId;
            var call = await db.Callouts.AsNoTracking().SingleAsync(x => x.ModuleId == moduleId);
            Assert.Equal(officers[i], call.RecipientUserId);
            Assert.Equal(brigades[i].BrigadeId, call.BrigadeId);
            Assert.Equal(coordinator, call.ResponsibleUserId);
            void Actor(Guid user) => actions.HttpContext.Items[RequirePermissionAttribute.ActorKey] =
                new AuthenticatedUser(user, true, UserRole.LiderBrigada, RolePermissions.For(UserRole.LiderBrigada));
            Actor(officers[(i+1)%3]);
            Assert.Equal(403, Assert.IsType<StatusCodeResult>(await actions.Notify(id, moduleId, "Evacuación", default)).StatusCode);
            Assert.Equal(403, Assert.IsType<StatusCodeResult>(await actions.NotifyAll(id, moduleId, default)).StatusCode);
            Actor(officers[i]);
            Assert.Equal(automatic, await db.NotificationEntries.AnyAsync(x => x.ModuleId == moduleId && x.Type == "incident.members"));
            Assert.IsType<NoContentResult>(await actions.NotifyAll(id, moduleId, default));
            Assert.IsType<NoContentResult>(await actions.NotifyAll(id, moduleId, default));
            Assert.IsType<NoContentResult>(await actions.Notify(id, moduleId, "Evacuación", default));
            Assert.IsType<ConflictResult>(await actions.Notify(id, moduleId, "Evacuación", default));
            var result = await db.Set<SpecialtyResult>().AsNoTracking().SingleAsync(x => x.ModuleId == moduleId);
            Assert.Equal("Avisos registrados", result.Result);
            Assert.Equal(clock.UtcNow, result.RecordedAtUtc);
            Assert.Equal(officers[i], result.ActorId);
        }
        Assert.Equal(modules[0].ModuleId,(await db.Incidents.SingleAsync()).ModuleId);
        Assert.Equal(responders.Order(), (await db.NotificationEntries.Where(x => x.Type == "incident.specialty")
            .Select(x => x.RecipientUserId).ToListAsync()).Order());
        Assert.Equal(9, await db.NotificationEntries.CountAsync());
        Assert.Equal(responders.Order(), (await db.NotificationEntries.Where(x => x.Type == "incident.members").Select(x => x.RecipientUserId).ToListAsync()).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandoffClosureAndMailboxPreserveOperationalHistory(bool closeEarly)
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        await using var db = database.NewContext();
        var id = Guid.NewGuid();
        var incident = new Incident { IncidentId = id, CurrentCoordinatorUserId = coordinator, OpenedAtUtc = clock.UtcNow };
        var successor = new UserAccount { UserId = Guid.NewGuid(), Role = UserRole.Mantenimiento, Username = "Encargado", NormalizedEmail = "A", NormalizedUsername = "A" };
        var witness = new UserAccount { UserId = Guid.NewGuid(), Role = UserRole.ComunidadTestigo, Username = "Testigo", NormalizedEmail = "B", NormalizedUsername = "B" };
        db.AddRange(incident, successor, witness);
        await db.SaveChangesAsync();
        var sender = new PersistentNotificationSender(db, clock);
        OperationsController As(Guid actor) => new(db, clock, new Lookup(leader), sender)
            { ControllerContext = Controller(db, actor).ControllerContext };
        var operations = As(coordinator);
        var evaluation = new Contracts.Incidents.EvaluationInput(Guid.NewGuid(), Contracts.Incidents.PreliminarySeverity.Grave);
        Assert.IsType<NoContentResult>(await operations.Evaluate(id, evaluation, default));
        Assert.Empty(db.NotificationEntries);
        var order = new Contracts.Incidents.OrderInput(Guid.NewGuid(), "Evacuar el piso");
        Assert.IsType<NoContentResult>(await operations.Order(id, order, default));
        Assert.IsType<NoContentResult>(await operations.Order(id, order, default));
        var notice = Assert.Single(db.NotificationEntries);
        Assert.Equal(leader, notice.RecipientUserId);
        Assert.Equal(order.Instruction, notice.Message);
        Assert.IsType<NoContentResult>(await operations.FireCall(id, new(Guid.NewGuid(), "Bomberos municipales", clock.UtcNow), default));
        Assert.Equal(3, await db.OperationalEntries.CountAsync());
        Assert.IsType<NoContentResult>(await Controller(db, coordinator).Propose(id, new(successor.UserId), default));
        Assert.IsType<NoContentResult>(await Controller(db, successor.UserId).Accept((await db.Handoffs.SingleAsync()).Id, default));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await operations.Close(id, default)).StatusCode);
        var assigned = As(successor.UserId);
        Assert.IsType<NoContentResult>(await assigned.Close(id, default));
        Assert.IsType<NoContentResult>(await assigned.Close(id, default));
        Assert.IsType<ConflictResult>(await assigned.Order(id, order with { RequestId = Guid.NewGuid() }, default));
        var closure = Assert.Single(db.NotificationEntries.Where(x => x.Type == "incident.closed"));
        Assert.Equal(witness.UserId, closure.RecipientUserId);
        Assert.Equal(successor.UserId, incident.ClosedByUserId);
        var closedAt = clock.UtcNow;
        var snapshot = (await new EfIncidentReader(db).GetByIdAsync(id))!;
        var audit = new EfAuditTrail(db, clock);
        var reports = new Api.Reports.IncidentFinalReportService(db, clock, audit);
        var suggestions = new Api.Suggestions.SuggestionService(db, new DevLocationCatalog(), clock, audit, reports);
        Assert.Null((await suggestions.WriteAsync(snapshot, witness.UserId, "Comentario inicial", default)).ErrorCode);
        Assert.Equal(0, await reports.EnsureDueReportsAsync());
        clock.Now += TimeSpan.FromHours(closeEarly ? 1 : 6);
        if (closeEarly)
        {
            var reader = new EfIncidentReader(db);
            Assert.IsType<NoContentResult>(await assigned.CloseMailbox(id, reader, suggestions, default));
            Assert.IsType<NoContentResult>(await assigned.CloseMailbox(id, reader, suggestions, default));
            Assert.Equal(successor.UserId, (await db.SuggestionMailboxClosures.SingleAsync()).ClosedByUserId);
        }
        Assert.NotNull((await suggestions.WriteAsync(snapshot, witness.UserId, "Fuera de plazo", default)).ErrorCode);
        Assert.Equal(closeEarly ? 0 : 1, await reports.EnsureDueReportsAsync());
        Assert.Single(await db.IncidentFinalReports.ToListAsync());
        Assert.Equal(0, await reports.EnsureDueReportsAsync());
        Assert.Single(db.IncidentSuggestions);
        Assert.Equal(closedAt, incident.ClosedAtUtc);
    }

    [SqlServerFact]
    public async Task ConcurrentManualAndAutoReserveOneCalloutOnSqlServer()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.EnvironmentVariable))
            { InitialCatalog = "JorgeRaceTest_" + Guid.NewGuid().ToString("N") };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            var incident = new Incident { IncidentId = Guid.NewGuid(), CurrentCoordinatorUserId = coordinator,
                InitialAlertRecipientUserId = coordinator, AutoDueAtUtc = clock.Now.UtcDateTime };
            db.Add(incident);
            await db.SaveChangesAsync();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> Attempt(Guid? actor)
            {
                await using var fresh = new AppDbContext(options);
                await gate.Task;
                return await Calls(fresh).RegisterAsync(incident.IncidentId, actor, default);
            }
            var attempts = new[] { Attempt(coordinator), Attempt(null) };
            gate.SetResult();
            Assert.Single(await Task.WhenAll(attempts), x => x);
            var call = await db.Callouts.SingleAsync();
            Assert.Equal(1, await db.NotificationEntries.CountAsync());

            var notice = new NotificationRequest(Guid.NewGuid(), incident.IncidentId, "incident.initial-alert", coordinator);
            async Task<NotificationResult> RetryNotice()
            {
                await using var fresh = new AppDbContext(options);
                return await new PersistentNotificationSender(fresh, clock).RegisterAndSendAsync(notice);
            }
            var receipts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RetryNotice()));
            Assert.Single(receipts.Distinct());
            Assert.Equal(1, await db.NotificationEntries.CountAsync(x => x.EventId == notice.EventId));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
