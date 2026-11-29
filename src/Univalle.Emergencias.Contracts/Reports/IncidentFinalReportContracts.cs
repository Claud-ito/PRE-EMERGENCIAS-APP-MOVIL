using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Medical;

namespace Univalle.Emergencias.Contracts.Reports;

public static class IncidentFinalReportRoutes
{
    public const string Base = ApiRoutes.ApiV1 + "/incident-reports";
    public static string Report(Guid reportId) => $"{Base}/{reportId}";
}

public static class IncidentFinalReportRules
{
    /// <summary>El informe se crea al cerrarse el buzón: seis horas después del cierre formal.</summary>
    public static readonly TimeSpan CreateAfterClosure = TimeSpan.FromHours(6);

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
    bool HasManualContent);

/// <summary>
/// Informe único del incidente (RF21). Los datos automáticos son de solo lectura y se leen de sus
/// registros fuente en cada consulta; solo los cuatro campos manuales se guardan en el informe.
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
    DateTimeOffset GeneratedAtUtc);

/// <summary>Únicos campos editables por SySO/Mantenimiento; no hay límite de 24 horas.</summary>
public sealed record UpdateIncidentFinalReportRequest(
    string? Description,
    string? Consequences,
    string? Cause,
    string? ActionsTaken);
