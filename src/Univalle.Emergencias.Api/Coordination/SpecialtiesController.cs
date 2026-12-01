using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Notifications;

namespace Univalle.Emergencias.Api.Coordination;

[ApiController, RequirePermission, Route("api/v1/coordination/{incidentId:guid}/modules/{moduleId:guid}/specialties")]
public sealed class SpecialtiesController(AppDbContext db, IBrigadeLeaderLookup leaders, INotificationSender sender,
    IServerClock clock) : ControllerBase
{
    private Guid Actor => ((AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!).UserId;

    [HttpGet]
    public async Task<IActionResult> Results(Guid incidentId, Guid moduleId, CancellationToken ct)
    {
        var leader = await leaders.GetCurrentLeaderAsync(moduleId, clock.UtcNow, ct);
        if (leader?.UserId != Actor && !await db.Incidents.AnyAsync(x => x.IncidentId == incidentId &&
            x.CurrentCoordinatorUserId == Actor, ct)) return StatusCode(403);
        return Ok(await db.Set<SpecialtyResult>().Where(x => x.IncidentId == incidentId && x.ModuleId == moduleId)
            .OrderBy(x => x.Specialty).ToListAsync(ct));
    }

    [HttpPost("~/api/v1/coordination/{incidentId:guid}/modules/{moduleId:guid}/notify-members")]
    public async Task<IActionResult> NotifyAll(Guid incidentId, Guid moduleId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var leader = await leaders.GetCurrentLeaderAsync(moduleId, clock.UtcNow, ct);
        if (leader?.UserId != Actor) return StatusCode(403);
        var incident = await db.Incidents.SingleOrDefaultAsync(x => x.IncidentId == incidentId && x.Status == IncidentStatuses.Active, ct);
        var call = await db.Callouts.SingleOrDefaultAsync(x => x.IncidentId == incidentId && x.ModuleId == moduleId && x.BrigadeId == leader.BrigadeId, ct);
        if (incident == null || call == null) return Conflict();
        await CalloutService.NotifyMembersAsync(db, sender, call, leader, await CalloutService.DescribeAsync(db, incident, ct), clock.UtcNow, ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPost("{specialty}")]
    public async Task<IActionResult> Notify(Guid incidentId, Guid moduleId, string specialty, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var leader = await leaders.GetCurrentLeaderAsync(moduleId, clock.UtcNow, ct);
        if (leader?.UserId != Actor) return StatusCode(403);
        if (!await db.Callouts.AnyAsync(x => x.IncidentId == incidentId && x.ModuleId == moduleId &&
            x.BrigadeId == leader.BrigadeId, ct) || !await db.Incidents.AnyAsync(x => x.IncidentId == incidentId &&
            x.Status == IncidentStatuses.Active, ct)) return NotFound();
        var recipients = leader.Members.Where(x => x.Specialty == specialty).Select(x => x.UserId).Distinct().ToArray();
        var result = recipients.Length == 0 ? "Sin integrantes" : "Avisos registrados";
        var updated = await db.Set<SpecialtyResult>().Where(x => x.IncidentId == incidentId && x.ModuleId == moduleId &&
            x.Specialty == specialty && x.RecordedAtUtc == null).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.ActorId, Actor).SetProperty(x => x.RecordedAtUtc, clock.UtcNow)
            .SetProperty(x => x.Result, result), ct);
        if (updated == 0) return Conflict();
        foreach (var recipient in recipients)
            await sender.RegisterAndSendAsync(new(Guid.NewGuid(), incidentId, "incident.specialty", recipient), ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }
}
