using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Medical;
using Univalle.Emergencias.Contracts.Suggestions;

namespace Univalle.Emergencias.Contracts.Reports;

public static class IncidentFinalReportRoutes
{
    public const string Base = ApiRoutes.ApiV1 + "/incident-reports";
    public static string Report(Guid reportId) => $"{Base}/{reportId}";
}

public static class IncidentFinalReportRules
{
    /// <summary>
    /// El informe se crea al cerrarse el buzón: seis horas después del cierre formal, o antes si el
    /// SySO/Mantenimiento asignado cierra el buzón.
    /// </summary>
    public static readonly TimeSpan CreateAfterClosure = SuggestionRules.MailboxDuration;

    public const int ManualFieldMaxLength = 4000;

    public const string InstitutionalContext = "UNIVALLE — Sub-sede Santa Cruz, Santa Cruz, Bolivia";
}

/// <summary>Ficha del informe en el apartado Incidentes: fecha del incidente, módulo y piso.</summary>
public sealed record IncidentFinalReportCard(
    Guid ReportId,
    Guid IncidentId,
    DateTimeOffset IncidentOpenedAtUtc,
    string ModuleName,
    string FloorName,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    bool HasManualContent,
    int Number = 0);

/// <summary>
/// Informe único del incidente (RF21). Los datos automáticos son de solo lectura y se leen de sus
/// registros fuente en cada consulta; solo los cuatro campos manuales se guardan en el informe.
/// <see cref="Number"/> es el número correlativo del informe ("No. 000001" en el PDF).
/// <see cref="Suggestions"/> son los aportes recibidos hasta el cierre del buzón y
/// <see cref="MedicalReferrals"/> la constancia de derivaciones (RF14) con el resumen clínico permitido.
/// </summary>
public sealed record IncidentFinalReportView(
    Guid ReportId,
    Guid IncidentId,
    string InstitutionalContext,
    IncidentType IncidentType,
    string ModuleName,
    string FloorName,
    DateTimeOffset IncidentOpenedAtUtc,
    DateTimeOffset? IncidentClosedAtUtc,
    DateTimeOffset CreatedAtUtc,
    string? ReportedByUsername,
    IReadOnlyList<InjuryRecordSummaryView> InvolvedPersons,
    string? Description,
    string? Consequences,
    string? Cause,
    string? ActionsTaken,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedByUsername,
    DateTimeOffset GeneratedAtUtc,
    int Number = 0,
    DateTimeOffset? MailboxClosedAtUtc = null,
    bool MailboxClosedEarly = false,
    IReadOnlyList<SuggestionView>? Suggestions = null,
    IReadOnlyList<MedicalReferralRecordView>? MedicalReferrals = null);

/// <summary>Únicos campos editables por SySO/Mantenimiento; no hay límite de 24 horas.</summary>
public sealed record UpdateIncidentFinalReportRequest(
    string? Description,
    string? Consequences,
    string? Cause,
    string? ActionsTaken);
