using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Contracts.Locations;

/// <summary>
/// RF18: ubicación durante un incidente activo. Solo se comparte con permiso voluntario y con la app en primer
/// plano; se guarda únicamente el último punto de cada persona y solo SySO/Mantenimiento lo consultan.
/// </summary>
public static class LiveLocationRoutes
{
    /// <summary>PUT: envía el último punto propio. DELETE: deja de compartir (<c>?reason=Stopped|Background</c>).</summary>
    public static string Mine(Guid incidentId) => $"{ApiRoutes.ApiV1}/incidents/{incidentId}/live-location/me";

    /// <summary>GET (SySO/Mantenimiento): último punto de cada persona, con su hora y si está desactualizado.</summary>
    public static string ForIncident(Guid incidentId) => $"{ApiRoutes.ApiV1}/incidents/{incidentId}/live-locations";

    /// <summary>GET (cualquier sesión): umbral vigente. PUT (SySO/Mantenimiento, apartado Ubicaciones): lo cambia.</summary>
    public const string Settings = ApiRoutes.ApiV1 + "/location-settings";
}

public static class LiveLocationRules
{
    public const int DefaultStaleAfterMinutes = 5;
    public const int MinStaleAfterMinutes = 1;
    public const int MaxStaleAfterMinutes = 60;
}

public static class LiveLocationErrorCodes
{
    public const string IncidentNotActive = "incident_not_active";
    public const string ConsentRequired = "location_consent_required";
    public const string ForegroundRequired = "location_foreground_required";
    /// <summary>El punto se capturó antes de que la persona dejara de compartir; se descarta.</summary>
    public const string CaptureAfterStop = "location_capture_after_stop";
}

public enum LiveLocationStopReason
{
    /// <summary>La persona pulsó Detener o retiró el permiso.</summary>
    Stopped,
    /// <summary>La app pasó a segundo plano o se cerró.</summary>
    Background
}

public enum LiveLocationState
{
    Sharing,
    Stopped,
    Background,
    IncidentClosed
}

/// <summary>
/// Punto enviado por la app. <see cref="Consent"/> y <see cref="Foreground"/> deben ser verdaderos: la app solo
/// envía después de que la persona aceptó compartir y mientras está en primer plano.
/// <see cref="CapturedAtUtc"/> vacío = hora de llegada.
/// </summary>
public sealed record ShareLiveLocationRequest(
    double? Latitude,
    double? Longitude,
    double? AccuracyMeters,
    DateTimeOffset? CapturedAtUtc,
    bool Consent,
    bool Foreground);

public sealed record LiveLocationView(
    Guid IncidentId,
    Guid UserId,
    string Username,
    UserRole Role,
    double Latitude,
    double Longitude,
    double? AccuracyMeters,
    DateTimeOffset CapturedAtUtc,
    DateTimeOffset ReceivedAtUtc,
    LiveLocationState State,
    bool IsStale,
    string StatusMessage);

/// <summary>Configuración del apartado Ubicaciones. Por defecto, cinco minutos.</summary>
public sealed record LocationSettingsView(
    int StaleAfterMinutes,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedByUsername);

public sealed record UpdateLocationSettingsRequest(int? StaleAfterMinutes);
