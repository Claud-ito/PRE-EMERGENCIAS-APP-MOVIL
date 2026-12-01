using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Locations;

namespace Univalle.Emergencias.Api.Locations;

/// <summary>RF18: último punto compartido por una persona en un incidente (una fila por persona e incidente).</summary>
public sealed class LiveLocation
{
    public Guid IncidentId { get; set; }
    public Guid UserId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AccuracyMeters { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }
    public DateTimeOffset ConsentedAtUtc { get; set; }
    public DateTimeOffset? StoppedAtUtc { get; set; }
    public LiveLocationStopReason? StopReason { get; set; }
}

/// <summary>Configuración única del apartado Ubicaciones (fila con Id = 1).</summary>
public sealed class LocationTrackingSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public int StaleAfterMinutes { get; set; } = LiveLocationRules.DefaultStaleAfterMinutes;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

public sealed class LiveLocationConfiguration : IEntityTypeConfiguration<LiveLocation>
{
    public void Configure(EntityTypeBuilder<LiveLocation> e)
    {
        e.ToTable("LiveLocations");
        e.HasKey(x => new { x.IncidentId, x.UserId });
        e.Property(x => x.StopReason).HasConversion<string>().HasMaxLength(20);
        e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LocationTrackingSettingsConfiguration : IEntityTypeConfiguration<LocationTrackingSettings>
{
    public void Configure(EntityTypeBuilder<LocationTrackingSettings> e)
    {
        e.ToTable("LocationTrackingSettings");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.ToTable(t => t.HasCheckConstraint("CK_LocationTrackingSettings_StaleAfterMinutes",
            $"[StaleAfterMinutes] BETWEEN {LiveLocationRules.MinStaleAfterMinutes} AND {LiveLocationRules.MaxStaleAfterMinutes}"));
    }
}

/// <summary>
/// RF18. La app envía el último punto solo con permiso voluntario y en primer plano; al detener, retirar el
/// permiso o pasar a segundo plano llama a DELETE y los puntos capturados antes de esa hora se descartan.
/// SySO/Mantenimiento ven el último punto y su hora; pasado el umbral configurado se marca desactualizado.
/// </summary>
[ApiController]
public sealed class LiveLocationsController(AppDbContext db, IServerClock clock, IAuditTrail audit) : ControllerBase
{
    [HttpPut("api/v1/incidents/{incidentId:guid}/live-location/me")]
    [RequirePermission]
    public async Task<IActionResult> Share(Guid incidentId, ShareLiveLocationRequest request, CancellationToken ct)
    {
        var actor = Actor;
        if (!request.Consent)
            return Fail(403, LiveLocationErrorCodes.ConsentRequired, "Para compartir tu ubicación primero debes aceptar hacerlo.");
        if (!request.Foreground)
            return Fail(409, LiveLocationErrorCodes.ForegroundRequired, "La ubicación solo se comparte con la aplicación abierta en pantalla.");
        if (request.Latitude is not (>= -90 and <= 90) || request.Longitude is not (>= -180 and <= 180))
            return Fail(400, ApiErrorCodes.InvalidInput, "La ubicación recibida no es válida.");
        if (request.AccuracyMeters is < 0 or > 100_000)
            return Fail(400, ApiErrorCodes.InvalidInput, "La precisión recibida no es válida.");
        var incident = await db.Incidents.AsNoTracking().Where(x => x.IncidentId == incidentId)
            .Select(x => new { x.Status, x.OpenedAtUtc }).SingleOrDefaultAsync(ct);
        if (incident is null) return Fail(404, ApiErrorCodes.NotFound, "El incidente no existe.");
        if (incident.Status != IncidentStatuses.Active)
            return Fail(409, LiveLocationErrorCodes.IncidentNotActive, "El incidente ya no está activo; no se reciben ubicaciones.");

        var now = clock.UtcNow.ToUniversalTime();
        var captured = (request.CapturedAtUtc ?? now).ToUniversalTime();
        if (captured > now.AddMinutes(2) || captured < incident.OpenedAtUtc.ToUniversalTime())
            return Fail(400, ApiErrorCodes.InvalidInput, "La hora de la ubicación no corresponde a este incidente.");
        var row = await db.LiveLocations.SingleOrDefaultAsync(x => x.IncidentId == incidentId && x.UserId == actor.UserId, ct);
        if (row?.StoppedAtUtc is { } stopped && captured <= stopped)
            return Fail(409, LiveLocationErrorCodes.CaptureAfterStop, "Dejaste de compartir tu ubicación; este punto ya no se guarda.");
        if (row is not null && row.StoppedAtUtc is null && captured < row.CapturedAtUtc)
            return Ok(await ViewAsync(row, ct)); // Llegó tarde un punto más antiguo: se conserva el último.

        var starting = row is null || row.StoppedAtUtc is not null;
        if (row is null)
        {
            row = new LiveLocation { IncidentId = incidentId, UserId = actor.UserId };
            db.LiveLocations.Add(row);
        }
        row.Latitude = request.Latitude.Value;
        row.Longitude = request.Longitude.Value;
        row.AccuracyMeters = request.AccuracyMeters;
        row.CapturedAtUtc = captured;
        row.ReceivedAtUtc = now;
        if (starting)
        {
            row.ConsentedAtUtc = now;
            row.StoppedAtUtc = null;
            row.StopReason = null;
            await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
                "live-location.start", "Incident", incidentId, incidentId), ct);
        }
        else await db.SaveChangesAsync(ct);
        return Ok(await ViewAsync(row, ct));
    }

    [HttpDelete("api/v1/incidents/{incidentId:guid}/live-location/me")]
    [RequirePermission]
    public async Task<IActionResult> Stop(Guid incidentId, LiveLocationStopReason reason = LiveLocationStopReason.Stopped,
        CancellationToken ct = default)
    {
        var actor = Actor;
        var row = await db.LiveLocations.SingleOrDefaultAsync(x => x.IncidentId == incidentId && x.UserId == actor.UserId, ct);
        if (row is null || row.StoppedAtUtc is not null) return NoContent();
        row.StoppedAtUtc = clock.UtcNow.ToUniversalTime();
        row.StopReason = reason;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            reason == LiveLocationStopReason.Background ? "live-location.background" : "live-location.stop",
            "Incident", incidentId, incidentId), ct);
        return NoContent();
    }

    [HttpGet("api/v1/incidents/{incidentId:guid}/live-locations")]
    [DianaAccess(PermissionCodes.CoordinateAssignedIncident)]
    public async Task<IActionResult> List(Guid incidentId, CancellationToken ct)
    {
        if (!await db.Incidents.AnyAsync(x => x.IncidentId == incidentId, ct))
            return Fail(404, ApiErrorCodes.NotFound, "El incidente no existe.");
        var rows = await db.LiveLocations.AsNoTracking().Where(x => x.IncidentId == incidentId).ToListAsync(ct);
        var views = await ViewsAsync(incidentId, rows, ct);
        var actor = (AuthenticatedUser)HttpContext.Items[DianaAccessAttribute.ActorKey]!;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "live-location.read", "Incident", incidentId, incidentId), ct);
        return Ok(views.OrderBy(x => x.IsStale).ThenByDescending(x => x.ReceivedAtUtc).ToArray());
    }

    [HttpGet("api/v1/location-settings")]
    [RequirePermission]
    public async Task<IActionResult> GetSettings(CancellationToken ct) => Ok(await SettingsViewAsync(ct));

    [HttpPut("api/v1/location-settings")]
    [DianaAccess(PermissionCodes.ManageLocations)]
    public async Task<IActionResult> UpdateSettings(UpdateLocationSettingsRequest request, CancellationToken ct)
    {
        if (request.StaleAfterMinutes is not { } minutes
            || minutes < LiveLocationRules.MinStaleAfterMinutes || minutes > LiveLocationRules.MaxStaleAfterMinutes)
            return Fail(400, ApiErrorCodes.InvalidInput,
                $"Indica un tiempo entre {LiveLocationRules.MinStaleAfterMinutes} y {LiveLocationRules.MaxStaleAfterMinutes} minutos.");
        var actor = (AuthenticatedUser)HttpContext.Items[DianaAccessAttribute.ActorKey]!;
        var settings = await db.LocationTrackingSettings.SingleOrDefaultAsync(x => x.Id == LocationTrackingSettings.SingletonId, ct);
        if (settings is null)
        {
            settings = new LocationTrackingSettings();
            db.LocationTrackingSettings.Add(settings);
        }
        settings.StaleAfterMinutes = minutes;
        settings.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
        settings.UpdatedByUserId = actor.UserId;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "location-settings.update", "LocationTrackingSettings", null,
            MetadataJson: $"{{\"staleAfterMinutes\":{minutes}}}"), ct);
        return Ok(await SettingsViewAsync(ct));
    }

    private AuthenticatedUser Actor => (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;

    private async Task<LocationSettingsView> SettingsViewAsync(CancellationToken ct)
    {
        var settings = await db.LocationTrackingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == LocationTrackingSettings.SingletonId, ct);
        if (settings is null) return new(LiveLocationRules.DefaultStaleAfterMinutes, null, null);
        var name = settings.UpdatedByUserId is { } id
            ? await db.Users.AsNoTracking().Where(x => x.UserId == id).Select(x => x.Username).SingleOrDefaultAsync(ct)
            : null;
        return new(settings.StaleAfterMinutes, settings.UpdatedAtUtc, name);
    }

    private async Task<LiveLocationView> ViewAsync(LiveLocation row, CancellationToken ct) =>
        (await ViewsAsync(row.IncidentId, [row], ct))[0];

    private async Task<LiveLocationView[]> ViewsAsync(Guid incidentId, IReadOnlyCollection<LiveLocation> rows, CancellationToken ct)
    {
        var threshold = TimeSpan.FromMinutes((await SettingsViewAsync(ct)).StaleAfterMinutes);
        var active = await db.Incidents.AsNoTracking()
            .AnyAsync(x => x.IncidentId == incidentId && x.Status == IncidentStatuses.Active, ct);
        var ids = rows.Select(x => x.UserId).ToList();
        var users = await db.Users.AsNoTracking().Where(x => ids.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => new { x.Username, x.Role }, ct);
        var now = clock.UtcNow.ToUniversalTime();
        return rows.Select(row =>
        {
            var state = !active ? LiveLocationState.IncidentClosed
                : row.StopReason == LiveLocationStopReason.Background ? LiveLocationState.Background
                : row.StoppedAtUtc is not null ? LiveLocationState.Stopped
                : LiveLocationState.Sharing;
            var stale = state != LiveLocationState.Sharing || now - row.ReceivedAtUtc > threshold;
            var at = row.ReceivedAtUtc.ToOffset(TimeSpan.FromHours(-4)).ToString("HH:mm");
            var message = state switch
            {
                LiveLocationState.IncidentClosed => $"Incidente cerrado. Último punto recibido a las {at}.",
                LiveLocationState.Background => $"La app pasó a segundo plano. Último punto a las {at} (desactualizado).",
                LiveLocationState.Stopped => $"Dejó de compartir. Último punto a las {at} (desactualizado).",
                _ when stale => $"Sin ubicación nueva desde las {at} (desactualizado).",
                _ => $"Compartiendo. Último punto a las {at}."
            };
            var user = users.GetValueOrDefault(row.UserId);
            return new LiveLocationView(row.IncidentId, row.UserId, user?.Username ?? "Cuenta eliminada",
                user?.Role ?? UserRole.ComunidadTestigo, row.Latitude, row.Longitude, row.AccuracyMeters,
                row.CapturedAtUtc, row.ReceivedAtUtc, state, stale, message);
        }).ToArray();
    }

    private static ObjectResult Fail(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
