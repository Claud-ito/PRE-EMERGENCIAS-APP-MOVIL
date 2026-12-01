using Univalle.Emergencias.Contracts.Common;

namespace Univalle.Emergencias.Contracts.Suggestions;

public static class SuggestionRoutes
{
    public const string Base = ApiRoutes.ApiV1 + "/suggestions";
    public const string ClosedIncidents = Base + "/incidents";
    public static string Thread(Guid incidentId) => ClosedIncidents + "/" + incidentId;

    /// <summary>
    /// POST: el SySO/Mantenimiento asignado cierra el buzón antes de las seis horas. No cambia el cierre formal
    /// del incidente; crea el informe final de inmediato.
    /// </summary>
    public static string CloseMailbox(Guid incidentId) => Thread(incidentId) + "/close";
}

public static class SuggestionErrorCodes
{
    public const string IncidentNotClosed = "incident_not_closed";
    public const string WindowClosed = "suggestion_window_closed";
    /// <summary>El buzón ya estaba cerrado (por vencimiento o cierre anticipado).</summary>
    public const string MailboxAlreadyClosed = "suggestion_mailbox_already_closed";
    /// <summary>Solo el SySO/Mantenimiento a cargo del incidente puede cerrar antes el buzón.</summary>
    public const string NotAssignedCoordinator = "not_assigned_coordinator";
}

public static class SuggestionRules
{
    /// <summary>Ventana normal del buzón tras el cierre formal del incidente.</summary>
    public static readonly TimeSpan MailboxDuration = TimeSpan.FromHours(6);
}

/// <summary>
/// Opción del selector Sugerencias → Incidente cerrado. <see cref="WriteUntilUtc"/> es el cierre efectivo del
/// buzón (seis horas o el cierre anticipado); <see cref="MailboxOpen"/> indica si todavía acepta aportes.
/// </summary>
public sealed record ClosedIncidentOption(
    Guid IncidentId,
    string ModuleName,
    string FloorName,
    DateTimeOffset ClosedAtUtc,
    DateTimeOffset? WriteUntilUtc = null,
    bool MailboxOpen = false);

public sealed record SuggestionView(
    Guid SuggestionId,
    Guid IncidentId,
    Guid AuthorUserId,
    string AuthorName,
    string Text,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Hilo del buzón. <see cref="ClosedAtUtc"/> es el cierre formal del incidente (no cambia con el cierre del
/// buzón). <see cref="WriteUntilUtc"/> es el cierre efectivo del buzón; <see cref="ClosedEarly"/> indica que
/// lo cerró antes el encargado. <see cref="StatusMessage"/> está listo para mostrarse.
/// </summary>
public sealed record SuggestionThreadView(
    Guid IncidentId,
    DateTimeOffset ClosedAtUtc,
    DateTimeOffset WriteUntilUtc,
    bool CanWrite,
    IReadOnlyList<SuggestionView> Suggestions,
    bool ClosedEarly = false,
    string? MailboxClosedByUsername = null,
    bool CanCloseMailbox = false,
    Guid? ReportId = null,
    string StatusMessage = "");

public sealed record CreateSuggestionRequest(string? Text);
