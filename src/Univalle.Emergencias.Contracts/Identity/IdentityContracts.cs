namespace Univalle.Emergencias.Contracts.Identity;

/// <summary>Roles operativos; Encargado es un actor abstracto y no una cuenta adicional.</summary>
public enum UserRole
{
    ComunidadTestigo,
    SySO,
    Mantenimiento,
    LiderBrigada,
    Brigadista,
    Medico
}

/// <summary>Permisos base. SA-01 define qué permisos se conceden y valida cada operación.</summary>
public static class PermissionCodes
{
    public const string ReportIncident = "incident.report";
    public const string CoordinateAssignedIncident = "incident.coordinate-assigned";
    public const string ManageUsers = "users.manage";
    public const string ManageLocations = "locations.manage";
    public const string ManageBrigades = "brigades.manage";
    public const string ManageSupportContacts = "support-contacts.manage";
    public const string ConfigureOwnAvailability = "availability.configure-own";
    public const string ReceiveNotifications = "notifications.receive";
    public const string RecordInjury = "injuries.record";
    /// <summary>SySO/Mantenimiento: solo nombre, edad, nivel de daño, lesión y tipo de atención (RF10).</summary>
    public const string ReadInjurySummary = "injuries.read-summary";
    /// <summary>SySO/Mantenimiento: informe único del incidente (RF21).</summary>
    public const string ManageIncidentReports = "incident-reports.manage";
    public const string ReadSuggestions = "suggestions.read";
    public const string WriteSuggestions = "suggestions.write";
}

/// <summary>
/// Identidad resuelta por el servidor. IsActive indica que la cuenta existe y su sesión es válida;
/// el estado personal Activa/Inactiva de RF03 no bloquea el acceso.
/// </summary>
public sealed record AuthenticatedUser(
    Guid UserId,
    bool IsActive,
    UserRole Role,
    IReadOnlySet<string> Permissions);

/// <summary>Lee la identidad de la solicitud; null indica ausencia de autenticación.</summary>
public interface IIdentityContext
{
    Task<AuthenticatedUser?> GetCurrentAsync(CancellationToken cancellationToken = default);
}
