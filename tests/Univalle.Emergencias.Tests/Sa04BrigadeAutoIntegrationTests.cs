using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Univalle.Emergencias.Api.Coordination;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Api.Notifications;
using Univalle.Emergencias.Api.Services;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Incidents;
using Xunit;

namespace Univalle.Emergencias.Tests;

public sealed class Sa04BrigadeAutoIntegrationTests
{
    [Fact]
    public async Task AutoUsesCurrentLeaderFromDianasBrigadeAndRealUserDirectory()
    {
        await using var host = await DianaIdentityHost.StartAsync();
        var firstLeader = await host.AddUserAsync("lider.primero", Contracts.Identity.UserRole.LiderBrigada);
        var nextLeader = await host.AddUserAsync("lider.relevo", Contracts.Identity.UserRole.LiderBrigada);
        await host.SignInAsync(Contracts.Identity.UserRole.SySO);
        var (module, _, _) = await host.StructureAsync("AUTO", "Auto", firstLeader.Email);
        using var scope = host.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Univalle.Emergencias.Api.Data.AppDbContext>();
        var audit = new EfAuditTrail(db, host.Clock);
        var callouts = new CalloutService(db, new BrigadeLeaderLookup(db), new PersistentNotificationSender(db, host.Clock), host.Clock, audit);
        var coordinator = Guid.NewGuid();

        var first = DueIncident(host.Clock, module.ModuleId, coordinator);
        db.Incidents.Add(first);
        await db.SaveChangesAsync();
        Assert.True(await callouts.RegisterAsync(first.IncidentId, null, default));
        Assert.Equal(firstLeader.UserId,
            (await db.NotificationEntries.SingleAsync(x => x.IncidentId == first.IncidentId)).RecipientUserId);

        host.Clock.Now += TimeSpan.FromMinutes(1);
        Assert.True((await host.Http.PutAsJsonAsync("api/v1/structure/authorizations/AUTO", new LeaderEmail(nextLeader.Email))).IsSuccessStatusCode);
        var second = DueIncident(host.Clock, module.ModuleId, coordinator);
        db.Incidents.Add(second);
        await db.SaveChangesAsync();
        Assert.True(await callouts.RegisterAsync(second.IncidentId, null, default));
        Assert.Equal(nextLeader.UserId,
            (await db.NotificationEntries.SingleAsync(x => x.IncidentId == second.IncidentId)).RecipientUserId);
        Assert.Equal(2, await db.AuditEntries.CountAsync(x => x.Action == "incident.callout.auto"));
    }

    private static Incident DueIncident(BrigadeClock clock, Guid moduleId, Guid coordinator) => new()
    {
        IncidentId = Guid.NewGuid(),
        ModuleId = moduleId,
        FloorId = Guid.NewGuid(),
        Type = IncidentType.PrimerosAuxilios,
        Status = IncidentStatuses.Active,
        OpenedAtUtc = clock.UtcNow.AddMinutes(-3),
        InitialAlertEventId = Guid.NewGuid(),
        InitialAlertRecipientUserId = coordinator,
        CurrentCoordinatorUserId = coordinator,
        AutoDueAtUtc = clock.UtcNow.UtcDateTime.AddSeconds(-1),
        ConcurrencyStamp = Guid.NewGuid()
    };
}
