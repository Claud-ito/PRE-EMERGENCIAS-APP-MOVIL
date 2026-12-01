using System.ComponentModel.DataAnnotations;
using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Notifications;

namespace Univalle.Emergencias.Api.Coordination;

public sealed class OperationalEntry
{
    [Key] public Guid RequestId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset RecordedAtUtc { get; set; }
    [MaxLength(24)] public string Kind { get; set; } = "";
    public PreliminarySeverity? Severity { get; set; }
    [MaxLength(1000)] public string? Text { get; set; }
    public Guid? RecipientId { get; set; }
    public DateTimeOffset? CalledAtUtc { get; set; }
}

[ApiController, RequirePermission(PermissionCodes.CoordinateAssignedIncident), Route("api/v1/coordination/{id:guid}")]
public sealed class OperationsController(AppDbContext db, IServerClock clock, IBrigadeLeaderLookup leaders,
    INotificationSender sender) : ControllerBase
{
    private Guid Actor => ((AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!).UserId;

    private Task<Incident?> LockAsync(Guid id, CancellationToken ct) =>
        (db.Database.IsSqlServer()
            ? db.Incidents.FromSqlInterpolated($"SELECT * FROM Incidents WITH (UPDLOCK) WHERE IncidentId = {id}")
            : db.Incidents.Where(x => x.IncidentId == id)).SingleOrDefaultAsync(ct);

    [HttpGet("operations")]
    public async Task<IActionResult> History(Guid id, CancellationToken ct)
    {
        var incident = await db.Incidents.AsNoTracking().SingleOrDefaultAsync(x => x.IncidentId == id, ct);
        if (incident == null) return NotFound();
        if (incident.CurrentCoordinatorUserId != Actor) return StatusCode(403);
        var entries = await db.OperationalEntries.AsNoTracking().Where(x => x.IncidentId == id).ToListAsync(ct);
        return Ok(new { incident.Status, incident.ClosedByUserId, incident.ClosedAtUtc, incident.MailboxClosedAtUtc,
            InitialSeverity = await db.IncidentReports.Where(x => x.IncidentId == id && x.IsInitial)
                .Select(x => (PreliminarySeverity?)x.PreliminarySeverity).SingleOrDefaultAsync(ct),
            Entries = entries.OrderBy(x => x.RecordedAtUtc).ThenBy(x => x.RequestId) });
    }

    [HttpPost("evaluations")]
    public Task<IActionResult> Evaluate(Guid id, EvaluationInput input, CancellationToken ct) =>
        Record(id, new() { RequestId = input.RequestId, Kind = "evaluation", Severity = input.Severity }, ct);

    [HttpPost("orders")]
    public Task<IActionResult> Order(Guid id, OrderInput input, CancellationToken ct) =>
        Record(id, new() { RequestId = input.RequestId, Kind = "order", Text = input.Instruction.Trim() }, ct);

    [HttpPost("fire-calls")]
    public Task<IActionResult> FireCall(Guid id, FireCallInput input, CancellationToken ct) =>
        Record(id, new() { RequestId = input.RequestId, Kind = "fire-call", Text = input.Service.Trim(),
            CalledAtUtc = input.CalledAtUtc.ToUniversalTime() }, ct);

    private async Task<IActionResult> Record(Guid id, OperationalEntry entry, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var incident = await LockAsync(id, ct);
        if (incident == null) return NotFound();
        if (incident.CurrentCoordinatorUserId != Actor) return StatusCode(403);
        if (entry.RequestId == Guid.Empty) return BadRequest();
        var prior = await db.OperationalEntries.FindAsync([entry.RequestId], ct);
        if (prior != null) return prior.IncidentId == id && prior.ActorId == Actor && prior.Kind == entry.Kind &&
            prior.Severity == entry.Severity && prior.Text == entry.Text && prior.CalledAtUtc == entry.CalledAtUtc ? NoContent() : Conflict();
        if (incident.Status != IncidentStatuses.Active) return Conflict();
        entry.IncidentId = id;
        entry.ActorId = Actor;
        entry.RecordedAtUtc = clock.UtcNow;
        if (entry.CalledAtUtc > entry.RecordedAtUtc || entry.CalledAtUtc < incident.OpenedAtUtc) return BadRequest();
        if (entry.Kind == "order")
        {
            var leader = await leaders.GetCurrentLeaderAsync(incident.ModuleId, entry.RecordedAtUtc, ct);
            if (leader == null) return Conflict("El módulo aún no tiene líder.");
            entry.RecipientId = leader.UserId;
            await sender.RegisterAndSendAsync(new(Guid.NewGuid(), id, "incident.order", leader.UserId,
                entry.Text, incident.ModuleId), ct);
        }
        db.OperationalEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPost("close")]
    public async Task<IActionResult> Close(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var incident = await LockAsync(id, ct);
        if (incident == null) return NotFound();
        if (incident.CurrentCoordinatorUserId != Actor) return StatusCode(403);
        if (incident.Status == IncidentStatuses.Closed) return NoContent();
        incident.ClosedAtUtc = clock.UtcNow;
        incident.ClosedByUserId = Actor;
        incident.AutoDueAtUtc = null;
        incident.Status = IncidentStatuses.Closed;
        incident.ConcurrencyStamp = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        var recipients = await db.Users.Where(x => x.DeletedAtUtc == null && x.UserId != Actor).Select(x => x.UserId).ToListAsync(ct);
        foreach (var recipient in recipients)
            await sender.RegisterAndSendAsync(new(Guid.NewGuid(), id, "incident.closed", recipient, "El incidente ha finalizado."), ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPost("mailbox/close")]
    public async Task<IActionResult> CloseMailbox(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var incident = await LockAsync(id, ct);
        if (incident == null) return NotFound();
        if (incident.CurrentCoordinatorUserId != Actor) return StatusCode(403);
        if (incident.ClosedAtUtc == null) return Conflict();
        if (incident.MailboxClosedAtUtc == null && clock.UtcNow < incident.ClosedAtUtc.Value.AddHours(6))
            incident.MailboxClosedAtUtc = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }
}
