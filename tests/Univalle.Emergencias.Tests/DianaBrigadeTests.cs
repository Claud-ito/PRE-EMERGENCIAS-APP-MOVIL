using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Services;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Tests.Incidents;
using Xunit;
using Microsoft.Extensions.DependencyInjection;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Api.Identity;

namespace Univalle.Emergencias.Tests;

public sealed class DianaBrigadeTests
{
    [Fact]
    public async Task AuthorizedStructureSurvivesReplacementAndAccountDeletion()
    {
        await using var database = await SqliteIncidentDatabase.CreateAsync();
        await using var db = database.NewContext();
        await VerifyStructure(db);
    }

    internal static async Task VerifyStructure(AppDbContext db)
    {
        var clock = new BrigadeClock();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["Identity:InstitutionalEmailDomains:0"] = "campus.test",
            ["Diana:BrigadeSpecialties:0"] = "Evacuación", ["Diana:BrigadeSpecialties:1"] = "Fuegos",
            ["Diana:BrigadeSpecialties:2"] = "Primeros auxilios"
        }).Build();
        var audit = new EfAuditTrail(db, clock);
        var structure = new ModuleStructureController(db, audit, config, clock) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var admin = new AuthenticatedUser(Guid.NewGuid(), true, UserRole.SySO, RolePermissions.For(UserRole.SySO));
        void Actor(AuthenticatedUser user) => structure.HttpContext.Items[RequirePermissionAttribute.ActorKey] = user;
        UserAccount Account(string name, UserRole role) => new() { UserId = Guid.NewGuid(), Username = name,
            NormalizedUsername = name.ToUpperInvariant(), Email = name + "@campus.test",
            NormalizedEmail = name.ToUpperInvariant() + "@CAMPUS.TEST", Role = role };
        var first = Account("first", UserRole.LiderBrigada);
        var next = Account("next", UserRole.LiderBrigada);
        var member = Account("member", UserRole.Brigadista);
        db.AddRange(first,next,member); await db.SaveChangesAsync();
        Actor(admin);
        Assert.IsType<NoContentResult>(await structure.Authorize("A", new(first.Email), default));
        Actor(new(first.UserId,true,first.Role,RolePermissions.For(first.Role)));
        var input = new StructureInput("Módulo A", "Brigada A", ["PB", "P1"]);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await structure.Initialize(input, default)).StatusCode);
        first.ConfirmedNormalizedEmail = first.NormalizedEmail; await db.SaveChangesAsync();
        Assert.IsType<NoContentResult>(await structure.Initialize(input, default));
        Assert.IsType<ConflictResult>(await structure.Initialize(input, default));
        var brigade = await db.Set<Brigade>().SingleAsync();
        var floors = await db.Set<LocationFloor>().OrderBy(x => x.Name).Select(x => x.FloorId).ToArrayAsync();
        var lookup = new BrigadeLeaderLookup(db);
        Assert.Equal(first.UserId,(await lookup.GetCurrentLeaderAsync(brigade.ModuleId, clock.Now))!.UserId);
        using var services = new ServiceCollection().AddSingleton<IBrigadeLeaderLookup>(lookup)
            .AddSingleton<IBrigadeUserDirectory>(new BrigadeUserDirectory(db)).BuildServiceProvider();
        structure.HttpContext.RequestServices = services;
        var controller = new BrigadesController(db,audit,clock,config) { ControllerContext = structure.ControllerContext };
        controller.HttpContext.Items[DianaAccessAttribute.ActorKey] = admin;
        Assert.IsType<BadRequestResult>(await controller.Members(brigade.BrigadeId, [new(member.UserId,"Inválida")],default));
        Assert.IsType<BadRequestResult>(await controller.Members(brigade.BrigadeId, [null!], default));
        member.IsActive = false; await db.SaveChangesAsync();
        Assert.IsType<BadRequestResult>(await controller.Members(brigade.BrigadeId, [new(member.UserId,"Evacuación")], default));
        member.IsActive = true; await db.SaveChangesAsync();
        Assert.IsType<NoContentResult>(await controller.Members(brigade.BrigadeId, [new(member.UserId,"Evacuación")],default));
        var status = Assert.IsType<ModuleBrigadeStatus>(Assert.IsType<OkObjectResult>(
            await controller.ModuleLeader(brigade.ModuleId, default)).Value);
        Assert.Equal(first.Username, status.Leader!.LeaderName);
        Assert.Equal(member.Username, Assert.Single(status.Leader.Members).DisplayName);
        var previousInstant = clock.UtcNow;
        clock.Now += TimeSpan.FromMinutes(1);
        Actor(admin);
        await structure.Authorize("A", new(next.Email), default);
        var historical = await lookup.GetCurrentLeaderAsync(brigade.ModuleId, previousInstant);
        Assert.Equal(first.UserId, historical!.UserId);
        Assert.Equal(member.UserId, Assert.Single(historical.Members).UserId);
        Assert.Null(await lookup.GetCurrentLeaderAsync(brigade.ModuleId, clock.Now));
        Actor(new(first.UserId,true,first.Role,RolePermissions.For(first.Role)));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await structure.Mine(default)).StatusCode);
        next.ConfirmedNormalizedEmail = next.NormalizedEmail;
        db.Remove(first); await db.SaveChangesAsync();
        await new ConfirmedBrigadeLeader(db, clock).RecordAsync(next.UserId, default);
        await new ConfirmedBrigadeLeader(db, clock).RecordAsync(next.UserId, default);
        Assert.Equal(next.UserId, (await db.Set<BrigadeModuleAssignment>().SingleAsync(x => x.EndedAtUtc == null)).LeaderUserId);
        Actor(new(next.UserId,true,next.Role,RolePermissions.For(next.Role)));
        Assert.IsType<OkObjectResult>(await structure.Mine(default));
        Assert.IsType<ConflictResult>(await structure.Initialize(input, default));
        var resolved = await lookup.GetCurrentLeaderAsync(brigade.ModuleId, clock.Now);
        Assert.Equal(next.UserId, resolved!.UserId); Assert.Equal(brigade.BrigadeId,resolved.BrigadeId);
        Assert.Equal(member.UserId,Assert.Single(resolved.Members).UserId);
        Assert.Equal(floors,await db.Set<LocationFloor>().OrderBy(x => x.Name).Select(x => x.FloorId).ToArrayAsync());
        db.ChangeTracker.Clear();
        db.Add(new Brigade { BrigadeId = Guid.NewGuid(), ModuleId = brigade.ModuleId, Name = "Otra" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}
internal sealed class BrigadeClock : IServerClock {
    public DateTimeOffset Now { get; set; } = new(2026, 11, 20, 21, 0, 0, TimeSpan.Zero);
    public DateTimeOffset UtcNow => Now;
}
public sealed class DianaBrigadeSqlServerTests : IAsyncLifetime
{
    private DbContextOptions<AppDbContext>? options;
    private string? databaseName;
    public async Task InitializeAsync() {
        var source = Environment.GetEnvironmentVariable(SqlServerFactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(source)) return;
        databaseName = "DianaBrigadesTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder(source) { InitialCatalog = databaseName };
        options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new AppDbContext(options); await db.Database.MigrateAsync();
    }
    public async Task DisposeAsync() {
        if (options is null || databaseName is null || !databaseName.StartsWith("DianaBrigadesTest_", StringComparison.Ordinal)) return;
        await using var db = new AppDbContext(options); await db.Database.EnsureDeletedAsync();
    }
    [SqlServerFact]
    public async Task MigrationRejectsSharedBrigadeAndPreservesResolvedHistory()
    {
        await using var db = new AppDbContext(options!);
        const string previous = "20261122155340_Jo03CoordinationAndDelivery";
        await db.Database.MigrateAsync(previous);
        var moduleA = Guid.NewGuid();
        var moduleB = Guid.NewGuid();
        var brigadeA = Guid.NewGuid();
        var brigadeB = Guid.NewGuid();
        var leader = Guid.NewGuid();
        var incident = Guid.NewGuid();
        var floor = Guid.NewGuid();
        var extra = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO LocationModules(ModuleId,Code,Name,IsActive) VALUES ({moduleA},'A','A',1),({moduleB},'B','B',1);
            INSERT INTO LocationFloors(FloorId,ModuleId,Name,IsActive) VALUES ({floor},{moduleA},'PB',1);
            INSERT INTO Brigades(BrigadeId,Name,LeaderUserId,IsActive) VALUES ({brigadeA},'BA',{leader},1);
            INSERT INTO BrigadeModuleAssignments(AssignmentId,BrigadeId,ModuleId,LeaderUserId,MembersJson,StartedAtUtc)
                VALUES (NEWID(),{brigadeA},{moduleA},{leader},'[]','2026-01-01'),({extra},{brigadeA},{moduleB},{leader},'[]','2026-01-01');
            INSERT INTO Incidents(IncidentId,ModuleId,FloorId,Type,Status,OpenedAtUtc,InitialAlertEventId,InitialAlertState,InitialAlertAttempts,ConcurrencyStamp)
                VALUES ({incident},{moduleA},{floor},'Incendio','Active','2026-01-02',NEWID(),'Dispatched',1,NEWID());
            INSERT INTO Callouts(IncidentId,RecipientUserId,Channel,OccurredAtUtc) VALUES ({incident},{leader},'AUTO','2026-01-02');
            """);
        var rejection = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync());
        Assert.Equal(51001, rejection.Number);
        Assert.Equal(previous, (await db.Database.GetAppliedMigrationsAsync()).Last());
        // Official correction in this disposable fixture retains the ended A-to-B assignment.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE BrigadeModuleAssignments SET EndedAtUtc='2026-01-03' WHERE AssignmentId={extra};
            INSERT INTO Brigades(BrigadeId,Name,LeaderUserId,IsActive) VALUES ({brigadeB},'BB',NEWID(),1);
            INSERT INTO BrigadeModuleAssignments(AssignmentId,BrigadeId,ModuleId,LeaderUserId,MembersJson,StartedAtUtc)
                VALUES (NEWID(),{brigadeB},{moduleB},NEWID(),'[]','2026-01-03');
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(moduleB,(await db.Set<Brigade>().FindAsync(brigadeB))!.ModuleId);
        Assert.Equal(moduleA,(await db.Set<LocationFloor>().FindAsync(floor))!.ModuleId);
        var call = await db.Callouts.SingleAsync();
        Assert.Equal(incident,call.IncidentId); Assert.Equal(brigadeA,call.BrigadeId);
        Assert.Equal(moduleA,call.ModuleId); Assert.Equal(leader,call.RecipientUserId);
        Assert.Equal(3,await db.Set<BrigadeModuleAssignment>().CountAsync());
    }

    [SqlServerFact]
    public async Task MigratedSqlServerPreservesModulesLeadersAndHistory() {
        await using var db = new AppDbContext(options!);
        await DianaBrigadeTests.VerifyStructure(db);
    }
}
