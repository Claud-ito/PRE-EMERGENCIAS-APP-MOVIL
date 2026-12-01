using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Api.Locations;
using Univalle.Emergencias.Api.Medical;
using Univalle.Emergencias.Api.Reports;
using Univalle.Emergencias.Api.Services;
using Univalle.Emergencias.Api.Suggestions;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Medical;
using Univalle.Emergencias.Contracts.Reports;
using Univalle.Emergencias.Contracts.Suggestions;
using Univalle.Emergencias.Tests.Incidents;
using Xunit;

namespace Univalle.Emergencias.Tests;

/// <summary>Sprint 3 de Alejandro: RF14 (derivación), RF21 (cierre del buzón e informe) y RF18 (ubicación).</summary>
public sealed class Al07Sprint3Tests : IAsyncLifetime
{
    private static readonly DateTimeOffset Opened = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Closed = Opened.AddHours(2);

    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private ManualClock time = null!;
    private SystemServerClock clock = null!;
    private AppDbContext db = null!;
    private Guid incidentId, moduleId, floorId;
    private UserAccount syso = null!, otherSyso = null!, medico = null!, comunidad = null!;

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        time = new ManualClock(Opened.AddMinutes(30));
        clock = new SystemServerClock(time);
        moduleId = Guid.NewGuid();
        floorId = Guid.NewGuid();
        incidentId = Guid.NewGuid();
        syso = User("syso.uno", UserRole.SySO);
        otherSyso = User("mant.dos", UserRole.Mantenimiento);
        medico = User("medico.uno", UserRole.Medico);
        comunidad = User("testigo.uno", UserRole.ComunidadTestigo);
        db.AddRange(syso, otherSyso, medico, comunidad);
        db.Add(new LocationModule { ModuleId = moduleId, Code = "M1", Name = "Módulo Uno" });
        db.Add(new LocationFloor { FloorId = floorId, ModuleId = moduleId, Name = "Planta baja" });
        db.Incidents.Add(new Incident
        {
            IncidentId = incidentId, ModuleId = moduleId, FloorId = floorId, Type = IncidentType.Incendio,
            Status = IncidentStatuses.Active, OpenedAtUtc = Opened, CurrentCoordinatorUserId = syso.UserId,
            InitialAlertEventId = Guid.NewGuid(), InitialAlertState = InitialAlertStates.NoCoverage,
            ConcurrencyStamp = Guid.NewGuid()
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    // ---------- RF14 ----------

    [Fact]
    public async Task ReferralIsRecordedByThePhysicianOnlyForExternalCareAndShowsInTheReport()
    {
        var external = await RecordAsync(InjuryCareType.Externa);
        var internalCare = await RecordAsync(InjuryCareType.Interna);
        var referrals = Controller(new MedicalReferralsController(db, Audit(), clock), medico);
        var input = new MedicalReferralInput("Hospital Obrero", "Dra. Pérez", Opened.AddMinutes(20), "2-2222222", "Traslado en ambulancia");

        var created = Assert.IsType<CreatedResult>(await referrals.Create(incidentId, external, input, default));
        var view = Assert.IsType<MedicalReferralView>(created.Value);
        Assert.Equal("Hospital Obrero", view.CenterName);
        Assert.Equal(medico.UserId, view.CalledByUserId);

        // Atención interna: no corresponde derivación.
        var conflict = Assert.IsType<ObjectResult>(await referrals.Create(incidentId, internalCare, input, default));
        Assert.Equal(409, conflict.StatusCode);
        Assert.Equal(MedicalReferralErrorCodes.RecordIsInternalCare, Code(conflict));

        // La hora de la llamada no puede ser futura ni anterior al incidente.
        var future = Assert.IsType<ObjectResult>(await referrals.Create(incidentId, external,
            input with { ContactedAtUtc = time.GetUtcNow().AddHours(1) }, default));
        Assert.Equal(400, future.StatusCode);
        var before = Assert.IsType<ObjectResult>(await referrals.Create(incidentId, external,
            input with { ContactedAtUtc = Opened.AddMinutes(-5) }, default));
        Assert.Equal(400, before.StatusCode);

        var updated = Assert.IsType<OkObjectResult>(await referrals.Update(incidentId, external, view.ReferralId,
            input with { Responsible = "Dr. Rojas" }, default));
        Assert.Equal("Dr. Rojas", Assert.IsType<MedicalReferralView>(updated.Value).Responsible);

        // SySO lee la constancia, pero no puede registrar.
        var asSyso = Controller(new MedicalReferralsController(db, Audit(), clock), syso);
        var list = Assert.IsType<OkObjectResult>(await asSyso.ListForIncident(incidentId, default));
        var rows = Assert.IsAssignableFrom<IEnumerable<MedicalReferralRecordView>>(list.Value).ToList();
        Assert.Equal(2, rows.Count);
        var derived = Assert.Single(rows, x => x.Derived);
        Assert.Equal("Dr. Rojas", Assert.Single(derived.Contacts).Responsible);
        Assert.False(DianaAccessAttribute.Allows(Actor(syso), PermissionCodes.RecordInjury, physician: true));
        var asCommunity = Controller(new MedicalReferralsController(db, Audit(), clock), comunidad);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeActionResult>(
            await asCommunity.ListForIncident(incidentId, default)).StatusCode);

        // El informe final la muestra como dato de solo lectura.
        await CloseIncidentAsync();
        time.Set(Closed.AddHours(6));
        await Reports().EnsureDueReportsAsync();
        var report = await ReportViewAsync();
        var inReport = Assert.Single(report.MedicalReferrals!, x => x.Derived);
        Assert.Equal("Hospital Obrero", Assert.Single(inReport.Contacts).CenterName);
        Assert.Equal(2, await db.AuditEntries.CountAsync(x => x.Action.StartsWith("medical-referral.")));
    }

    // ---------- RF21 ----------

    [Fact]
    public async Task OnlyTheAssignedCoordinatorClosesTheMailboxAndOneReportIsCreated()
    {
        await CloseIncidentAsync();
        time.Set(Closed.AddHours(1));
        var suggestions = Suggestions();
        var incident = (await new EfIncidentReader(db).GetByIdAsync(incidentId))!;
        Assert.Null((await suggestions.WriteAsync(incident, comunidad.UserId, "Señalizar mejor la salida.", default)).ErrorCode);

        var stranger = await suggestions.CloseMailboxAsync(incident, Actor(otherSyso), default);
        Assert.Equal(403, stranger.Status);
        Assert.Equal(SuggestionErrorCodes.NotAssignedCoordinator, stranger.ErrorCode);
        var community = await suggestions.CloseMailboxAsync(incident, Actor(comunidad), default);
        Assert.Equal(403, community.Status);
        Assert.Empty(await db.IncidentFinalReports.ToListAsync());

        var closed = await suggestions.CloseMailboxAsync(incident, Actor(syso), default);
        Assert.Equal(200, closed.Status);
        Assert.False(closed.Value!.CanWrite);
        Assert.True(closed.Value.ClosedEarly);
        Assert.NotNull(closed.Value.ReportId);

        var late = await Suggestions().WriteAsync(incident, comunidad.UserId, "Ya no entra", default);
        Assert.Equal(SuggestionErrorCodes.WindowClosed, late.ErrorCode);
        Assert.Contains("cerró", late.ErrorTitle);
        var again = await Suggestions().CloseMailboxAsync(incident, Actor(syso), default);
        Assert.Equal(409, again.Status);

        // El worker no duplica el informe ni a las seis horas.
        time.Set(Closed.AddHours(7));
        Assert.Equal(0, await Reports().EnsureDueReportsAsync());
        var report = Assert.Single(await db.IncidentFinalReports.ToListAsync());
        Assert.Equal(1, report.Number);
        var view = await ReportViewAsync();
        Assert.True(view.MailboxClosedEarly);
        Assert.Equal("Señalizar mejor la salida.", Assert.Single(view.Suggestions!).Text);
        Assert.Single(await db.AuditEntries.Where(x => x.Action == "suggestion-mailbox.close").ToListAsync());
    }

    [Fact]
    public async Task WorkerCreatesNumberedReportsAtSixHoursWithoutDuplicates()
    {
        await CloseIncidentAsync();
        var second = Guid.NewGuid();
        db.Incidents.Add(new Incident
        {
            IncidentId = second, ModuleId = moduleId, FloorId = floorId, Type = IncidentType.Incendio,
            Status = IncidentStatuses.Closed, OpenedAtUtc = Opened, ClosedAtUtc = Closed.AddMinutes(30),
            InitialAlertEventId = Guid.NewGuid(), InitialAlertState = InitialAlertStates.NoCoverage,
            ConcurrencyStamp = Guid.NewGuid()
        });
        await db.SaveChangesAsync();

        time.Set(Closed.AddHours(6).AddTicks(-1));
        Assert.Equal(0, await Reports().EnsureDueReportsAsync());
        Assert.Null(await Reports().EnsureReportAsync(incidentId));

        time.Set(Closed.AddHours(6));
        Assert.Equal(1, await Reports().EnsureDueReportsAsync());
        time.Set(Closed.AddHours(30)); // Sin límite de 24 horas.
        Assert.Equal(1, await Reports().EnsureDueReportsAsync());
        Assert.Equal(0, await Reports().EnsureDueReportsAsync());
        var reports = await db.IncidentFinalReports.OrderBy(x => x.Number).ToListAsync();
        Assert.Equal([1, 2], reports.Select(x => x.Number));
        Assert.Equal([incidentId, second], reports.Select(x => x.IncidentId));
    }

    // ---------- RF18 ----------

    [Fact]
    public async Task LocationIsSharedVoluntarilyInForegroundAndOnlySysoSeesTheLastPoint()
    {
        var mine = LocationsController(comunidad);
        var point = new ShareLiveLocationRequest(-16.5, -68.13, 12, null, Consent: true, Foreground: true);

        Assert.Equal(LiveLocationErrorCodes.ConsentRequired,
            Code(await mine.Share(incidentId, point with { Consent = false }, default)));
        Assert.Equal(LiveLocationErrorCodes.ForegroundRequired,
            Code(await mine.Share(incidentId, point with { Foreground = false }, default)));
        Assert.Equal(400, Status(await mine.Share(incidentId, point with { Latitude = 95 }, default)));

        Assert.IsType<OkObjectResult>(await mine.Share(incidentId, point, default));
        time.Set(time.GetUtcNow().AddMinutes(1));
        var moved = Assert.IsType<OkObjectResult>(await mine.Share(incidentId,
            point with { Latitude = -16.51, CapturedAtUtc = time.GetUtcNow() }, default));
        Assert.Equal(LiveLocationState.Sharing, Assert.IsType<LiveLocationView>(moved.Value).State);
        Assert.Single(await db.LiveLocations.ToListAsync()); // Solo el último punto.

        var asSyso = LocationsController(syso);
        var seen = Assert.Single(Views(await asSyso.List(incidentId, default)));
        Assert.Equal(-16.51, seen.Latitude);
        Assert.False(seen.IsStale);
        Assert.Equal("testigo.uno", seen.Username);
        Assert.False(DianaAccessAttribute.Allows(Actor(comunidad), PermissionCodes.CoordinateAssignedIncident, physician: false));

        // Pasado el umbral (5 minutos por defecto) el punto queda desactualizado.
        time.Set(time.GetUtcNow().AddMinutes(5).AddSeconds(1));
        Assert.True(Assert.Single(Views(await asSyso.List(incidentId, default))).IsStale);

        // El umbral se cambia en Ubicaciones.
        Assert.Equal(400, Status(await asSyso.UpdateSettings(new UpdateLocationSettingsRequest(0), default)));
        var settings = Assert.IsType<OkObjectResult>(await asSyso.UpdateSettings(new UpdateLocationSettingsRequest(10), default));
        Assert.Equal(10, Assert.IsType<LocationSettingsView>(settings.Value).StaleAfterMinutes);
        Assert.False(Assert.Single(Views(await asSyso.List(incidentId, default))).IsStale);

        // Al pasar a segundo plano deja de compartir y se descartan puntos anteriores a esa hora.
        var capturedBefore = time.GetUtcNow();
        time.Set(capturedBefore.AddSeconds(10));
        Assert.IsType<NoContentResult>(await mine.Stop(incidentId, LiveLocationStopReason.Background, default));
        Assert.Equal(LiveLocationErrorCodes.CaptureAfterStop,
            Code(await mine.Share(incidentId, point with { CapturedAtUtc = capturedBefore }, default)));
        var stopped = Assert.Single(Views(await asSyso.List(incidentId, default)));
        Assert.Equal(LiveLocationState.Background, stopped.State);
        Assert.True(stopped.IsStale);

        // Al cerrar el incidente no se reciben más puntos.
        await CloseIncidentAsync();
        Assert.Equal(LiveLocationErrorCodes.IncidentNotActive, Code(await mine.Share(incidentId, point, default)));
        Assert.Equal(LiveLocationState.IncidentClosed, Assert.Single(Views(await asSyso.List(incidentId, default))).State);
    }

    // ---------- Apoyo ----------

    private static UserAccount User(string username, UserRole role)
    {
        var user = new UserAccount
        {
            UserId = Guid.NewGuid(), Username = username, NormalizedUsername = username.ToUpperInvariant(),
            Email = $"{username}@univalle.edu", NormalizedEmail = $"{username}@univalle.edu".ToUpperInvariant(),
            FullName = username, Role = role, CreatedAtUtc = Opened, UpdatedAtUtc = Opened
        };
        PasswordCredentials.Set(user, "clave-de-prueba-segura");
        return user;
    }

    private static AuthenticatedUser Actor(UserAccount user) =>
        new(user.UserId, true, user.Role, RolePermissions.For(user.Role));

    private EfAuditTrail Audit() => new(db, clock);
    private IncidentFinalReportService Reports() => new(db, clock, Audit());
    private SuggestionService Suggestions() => new(db, new LocationCatalog(db), clock, Audit(), Reports());

    private T Controller<T>(T controller, UserAccount user) where T : ControllerBase
    {
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Items[DianaAccessAttribute.ActorKey] = Actor(user);
        controller.HttpContext.Items[RequirePermissionAttribute.ActorKey] = Actor(user);
        return controller;
    }

    private LiveLocationsController LocationsController(UserAccount user) =>
        Controller(new LiveLocationsController(db, clock, Audit()), user);

    private async Task<Guid> RecordAsync(InjuryCareType care)
    {
        var record = new InjuryRecord
        {
            InjuryRecordId = Guid.NewGuid(), IncidentId = incidentId, PhysicianUserId = medico.UserId,
            CreatedAtUtc = Opened.AddMinutes(10), PatientName = "Persona " + care, Age = 21,
            DamageLevel = InjuryDamageLevel.Leve, Injury = "Contusión", InjuryDescription = "Golpe leve.", CareType = care
        };
        db.Add(record);
        await db.SaveChangesAsync();
        return record.InjuryRecordId;
    }

    private async Task CloseIncidentAsync()
    {
        var incident = await db.Incidents.SingleAsync(x => x.IncidentId == incidentId);
        incident.Status = IncidentStatuses.Closed;
        incident.ClosedAtUtc = Closed;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private async Task<IncidentFinalReportView> ReportViewAsync()
    {
        var report = await db.IncidentFinalReports.SingleAsync(x => x.IncidentId == incidentId);
        var controller = Controller(new IncidentFinalReportsController(db, Reports(), clock, Audit()), syso);
        return Assert.IsType<IncidentFinalReportView>(Assert.IsType<OkObjectResult>(await controller.Get(report.ReportId, default)).Value);
    }

    private static LiveLocationView[] Views(IActionResult result) =>
        Assert.IsAssignableFrom<IEnumerable<LiveLocationView>>(Assert.IsType<OkObjectResult>(result).Value).ToArray();

    private static int? Status(IActionResult result) => Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode;

    private static string? Code(IActionResult result) =>
        Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(result).Value).Extensions["code"] as string;
}
