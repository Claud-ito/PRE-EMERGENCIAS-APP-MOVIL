using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Contracts.Locations;

/// <summary>
/// Rutas del flujo anterior por incidente, conservadas como referencia de compatibilidad. Ya no se publican;
/// el flujo vigente usa <see cref="FireLocationRoutes"/>.
/// </summary>
public static class LiveLocationRoutes
{
    /// <summary>Ruta histórica; su acción ya no se publica.</summary>
    public static string Mine(Guid incidentId) => $"{ApiRoutes.ApiV1}/incidents/{incidentId}/live-location/me";

    /// <summary>Ruta histórica; su acción ya no se publica.</summary>
    public static string ForIncident(Guid incidentId) => $"{ApiRoutes.ApiV1}/incidents/{incidentId}/live-locations";

    /// <summary>Ruta histórica de configuración; ya no se publica ni se usa en la aplicación.</summary>
    public const string Settings = ApiRoutes.ApiV1 + "/location-settings";
}

/// <summary>Rastreo global que se activa mientras exista al menos un incendio abierto.</summary>
public static class FireLocationRoutes
{
    public const string ActiveIncidents = ApiRoutes.ApiV1 + "/fire-location/active-incidents";
    public static string Mine(Guid incidentId) => $"{ApiRoutes.ApiV1}/fire-location/incidents/{incidentId}/me";
    public const string Map = ApiRoutes.ApiV1 + "/fire-location/map";
}

public sealed record ActiveFireIncidentSet(Guid[] IncidentIds);

/// <summary>Una ubicación mostrada como punto azul en el mapa global.</summary>
public sealed record FireLocationMapPoint(
    Guid UserId,
    string Username,
    UserRole Role,
    double Latitude,
    double Longitude,
    double? AccuracyMeters,
    DateTimeOffset CapturedAtUtc,
    DateTimeOffset ReceivedAtUtc);

public sealed record FireLocationMapResponse(
    bool IsTrackingActive,
    int ActiveFireCount,
    FireLocationMapPoint[] Locations);

public static class LiveLocationRules
{
    /// <summary>Valores históricos; el flujo vigente no calcula ni muestra inactividad.</summary>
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
    /// <summary>Valor histórico del flujo anterior.</summary>
    Stopped,
    /// <summary>Valor histórico del flujo anterior.</summary>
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

/// <summary>Respuesta histórica del mapa por incidente; el mapa actual usa FireLocationMapPoint.</summary>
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

/// <summary>Configuración histórica de inactividad; el flujo actual no la consulta.</summary>
public sealed record LocationSettingsView(
    int StaleAfterMinutes,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedByUsername);

public sealed record UpdateLocationSettingsRequest(int? StaleAfterMinutes);
