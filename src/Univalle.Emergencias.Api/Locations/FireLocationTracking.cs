using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Turns;

namespace Univalle.Emergencias.Api.Locations;

/// <summary>
/// RF18: activa la captura mientras haya incendios abiertos. La app comunica la última ubicación de cada
/// persona a los incendios activos; el mapa agrupa esos registros y entrega un punto azul por usuario.
/// </summary>
[ApiController]
public sealed class FireLocationTrackingController(
    AppDbContext db,
    IServerClock clock,
    IAuditTrail audit,
    ITurnResolver turns) : ControllerBase
{
    [HttpGet("api/v1/fire-location/active-incidents")]
    [RequirePermission(PermissionCodes.ReceiveNotifications)]
    public async Task<IActionResult> ActiveIncidents(CancellationToken ct)
    {
        var ids = await ActiveFires().OrderBy(x => x.OpenedAtUtc)
            .Select(x => x.IncidentId).ToArrayAsync(ct);
        return Ok(new ActiveFireIncidentSet(ids));
    }

    [HttpPut("api/v1/fire-location/incidents/{incidentId:guid}/me")]
    [RequirePermission(PermissionCodes.ReceiveNotifications)]
    public async Task<IActionResult> Share(Guid incidentId, ShareLiveLocationRequest request, CancellationToken ct)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
        if (!request.Consent)
            return Fail(403, LiveLocationErrorCodes.ConsentRequired,
                "Para compartir tu ubicación primero debes aceptar hacerlo.");
        if (!request.Foreground)
            return Fail(409, LiveLocationErrorCodes.ForegroundRequired,
                "La ubicación solo se comparte con la aplicación abierta en pantalla.");
        if (request.Latitude is not (>= -90 and <= 90) || request.Longitude is not (>= -180 and <= 180))
            return Fail(400, ApiErrorCodes.InvalidInput, "La ubicación recibida no es válida.");
        if (request.AccuracyMeters is < 0 or > 100_000)
            return Fail(400, ApiErrorCodes.InvalidInput, "La precisión recibida no es válida.");

        var incident = await ActiveFires().Where(x => x.IncidentId == incidentId)
            .Select(x => new { x.OpenedAtUtc }).SingleOrDefaultAsync(ct);
        if (incident is null)
            return Fail(409, LiveLocationErrorCodes.IncidentNotActive,
                "Este incendio ya se cerró o no hay un incendio activo para compartir la ubicación.");

        var now = clock.UtcNow.ToUniversalTime();
        var captured = (request.CapturedAtUtc ?? now).ToUniversalTime();
        if (captured > now.AddMinutes(2) || captured < incident.OpenedAtUtc.ToUniversalTime())
            return Fail(400, ApiErrorCodes.InvalidInput, "La hora de la ubicación no corresponde a este incendio.");

        var row = await db.LiveLocations.SingleOrDefaultAsync(
            x => x.IncidentId == incidentId && x.UserId == actor.UserId, ct);
        if (row is not null && captured < row.CapturedAtUtc)
            return NoContent(); // Una actualización atrasada no reemplaza el punto más reciente.

        var starting = row is null || row.StoppedAtUtc is not null;
        if (row is null)
        {
            row = new LiveLocation { IncidentId = incidentId, UserId = actor.UserId };
            db.LiveLocations.Add(row);
        }

        row.Latitude = request.Latitude!.Value;
        row.Longitude = request.Longitude!.Value;
        row.AccuracyMeters = request.AccuracyMeters;
        row.CapturedAtUtc = captured;
        row.ReceivedAtUtc = now;
        row.StoppedAtUtc = null;
        row.StopReason = null;
        if (starting) row.ConsentedAtUtc = now;

        if (starting)
        {
            await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
                "live-location.fire-start", "Incident", incidentId, incidentId), ct);
        }
        else
        {
            await db.SaveChangesAsync(ct);
        }

        return NoContent();
    }

    [HttpGet("api/v1/fire-location/map")]
    [DianaAccess(PermissionCodes.CoordinateAssignedIncident)]
    public async Task<IActionResult> Map(CancellationToken ct)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[DianaAccessAttribute.ActorKey]!;
        var coverage = await turns.ResolveAsync(clock.UtcNow.ToUniversalTime(), ct);
        if (coverage?.CoordinatorUserId != actor.UserId)
            return Fail(403, "location_not_active_coordinator",
                "El mapa solo está disponible para el encargado de SySO o Mantenimiento que está de turno.");

        var incidentIds = await ActiveFires().OrderBy(x => x.OpenedAtUtc)
            .Select(x => x.IncidentId).ToArrayAsync(ct);
        if (incidentIds.Length == 0)
            return Ok(new FireLocationMapResponse(false, 0, []));

        var latestByIncident = await db.LiveLocations.AsNoTracking()
            .Where(x => incidentIds.Contains(x.IncidentId) && x.StoppedAtUtc == null)
            .OrderByDescending(x => x.ReceivedAtUtc)
            .ToListAsync(ct);
        var latestByUser = latestByIncident
            .GroupBy(x => x.UserId)
            .Select(group => group.First())
            .ToArray();
        var userIds = latestByUser.Select(x => x.UserId).ToArray();
        var users = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => new { x.Username, x.Role }, ct);

        var points = latestByUser.Select(row =>
        {
            var user = users.GetValueOrDefault(row.UserId);
            return new FireLocationMapPoint(row.UserId, user?.Username ?? "Cuenta eliminada",
                user?.Role ?? UserRole.ComunidadTestigo, row.Latitude, row.Longitude, row.AccuracyMeters,
                row.CapturedAtUtc, row.ReceivedAtUtc);
        }).OrderBy(x => x.Username, StringComparer.OrdinalIgnoreCase).ToArray();

        return Ok(new FireLocationMapResponse(true, incidentIds.Length, points));
    }

    private IQueryable<Incident> ActiveFires() => db.Incidents.AsNoTracking()
        .Where(incident => incident.Status == IncidentStatuses.Active
            && (incident.Type == IncidentType.Incendio
                || db.IncidentReports.Any(report => report.IncidentId == incident.IncidentId
                    && report.Type == IncidentType.Incendio)));

    private static ObjectResult Fail(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
