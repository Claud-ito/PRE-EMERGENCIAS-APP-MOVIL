using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Incidents;

namespace Univalle.Emergencias.Contracts.Medical;

public static class InjuryRecordRoutes
{
    /// <summary>Fichas completas del incidente: solo el médico.</summary>
    public static string ForIncident(Guid incidentId) =>
        $"{ApiRoutes.ApiV1}/incidents/{incidentId}/injury-records";

    public static string Record(Guid incidentId, Guid recordId) =>
        $"{ForIncident(incidentId)}/{recordId}";

    /// <summary>Datos para el PDF imprimible, filtrados según el rol que lo pide.</summary>
    public static string Document(Guid incidentId, Guid recordId) =>
        $"{Record(incidentId, recordId)}/document";

    /// <summary>Cinco campos autorizados para SySO/Mantenimiento.</summary>
    public static string Summaries(Guid incidentId) =>
        $"{ApiRoutes.ApiV1}/incidents/{incidentId}/injury-summaries";
}

public static class InjuryRecordLimits
{
    public const string NotApplicableCareer = "No aplica";
    public const int NameMaxLength = 150;
    public const int CareerMaxLength = 150;
    public const int InjuryMaxLength = 200;
    public const int DescriptionMaxLength = 1500;
    public const int MinAge = 0;
    public const int MaxAge = 120;
}

public enum InjuryDamageLevel
{
    Leve,
    MedioGrave,
    Grave
}

public enum InjuryCareType
{
    Externa,
    Interna
}

/// <summary>Campos de la ficha de accidentado (RF10). Carrera admite «No aplica».</summary>
public sealed record InjuryRecordInput(
    string? PatientName,
    string? Career,
    int? Age,
    InjuryDamageLevel? DamageLevel,
    string? Injury,
    string? InjuryDescription,
    InjuryCareType? CareType);

/// <summary>Ficha completa: solo la consulta el médico.</summary>
public sealed record InjuryRecordView(
    Guid InjuryRecordId,
    Guid IncidentId,
    string PatientName,
    string Career,
    int Age,
    InjuryDamageLevel DamageLevel,
    string Injury,
    string InjuryDescription,
    InjuryCareType CareType,
    Guid PhysicianUserId,
    string? PhysicianUsername,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedByUsername);

/// <summary>Vista para SySO/Mantenimiento: no incluye Carrera ni Descripción de lesión.</summary>
public sealed record InjuryRecordSummaryView(
    Guid InjuryRecordId,
    string PatientName,
    int Age,
    InjuryDamageLevel DamageLevel,
    string Injury,
    InjuryCareType CareType);

/// <summary>
/// Datos para la ficha imprimible en PDF. Para SySO/Mantenimiento, <see cref="Career"/> e
/// <see cref="InjuryDescription"/> llegan nulos y <see cref="IsRestrictedView"/> es true.
/// </summary>
public sealed record InjuryRecordDocument(
    Guid InjuryRecordId,
    Guid IncidentId,
    IncidentType IncidentType,
    string ModuleName,
    string FloorName,
    DateTimeOffset IncidentOpenedAtUtc,
    string PatientName,
    string? Career,
    int Age,
    InjuryDamageLevel DamageLevel,
    string Injury,
    string? InjuryDescription,
    InjuryCareType CareType,
    string? PhysicianUsername,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset GeneratedAtUtc,
    bool IsRestrictedView);

/// <summary>
/// RF14: derivación y contacto médico externo por persona atendida. Si la ficha es de atención Interna no
/// hay derivación; si es Externa, el médico registra cada llamada al centro (centro, responsable y hora).
/// </summary>
public static class MedicalReferralRoutes
{
    /// <summary>GET (médico o SySO/Mantenimiento): llamadas de una persona. POST (médico): registra una llamada.</summary>
    public static string ForRecord(Guid incidentId, Guid recordId) =>
        $"{InjuryRecordRoutes.Record(incidentId, recordId)}/referrals";

    /// <summary>PUT (médico): corrige una llamada registrada.</summary>
    public static string Referral(Guid incidentId, Guid recordId, Guid referralId) =>
        $"{ForRecord(incidentId, recordId)}/{referralId}";

    /// <summary>GET: constancia del incidente con el resumen clínico permitido y las llamadas de cada persona.</summary>
    public static string ForIncident(Guid incidentId) =>
        $"{ApiRoutes.ApiV1}/incidents/{incidentId}/medical-referrals";
}

public static class MedicalReferralLimits
{
    public const int CenterMaxLength = 150;
    public const int ResponsibleMaxLength = 150;
    public const int PhoneMaxLength = 30;
    public const int NotesMaxLength = 500;
}

public static class MedicalReferralErrorCodes
{
    /// <summary>La ficha está marcada como atención Interna: primero hay que cambiarla a Externa.</summary>
    public const string RecordIsInternalCare = "injury_record_internal_care";
}

/// <summary>
/// Llamada del médico a un centro externo. <see cref="ContactedAtUtc"/> vacío = ahora; no puede ser futura
/// ni anterior a la apertura del incidente. <see cref="Responsible"/> es la persona del centro que recibió el caso.
/// </summary>
public sealed record MedicalReferralInput(
    string? CenterName,
    string? Responsible,
    DateTimeOffset? ContactedAtUtc = null,
    string? CenterPhone = null,
    string? Notes = null);

public sealed record MedicalReferralView(
    Guid ReferralId,
    Guid IncidentId,
    Guid InjuryRecordId,
    string CenterName,
    string Responsible,
    string? CenterPhone,
    string? Notes,
    DateTimeOffset ContactedAtUtc,
    Guid CalledByUserId,
    string? CalledByUsername,
    DateTimeOffset RecordedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>Constancia por persona: resumen clínico permitido (cinco campos) y sus llamadas externas.</summary>
public sealed record MedicalReferralRecordView(
    InjuryRecordSummaryView Person,
    bool Derived,
    IReadOnlyList<MedicalReferralView> Contacts);
