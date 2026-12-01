using Univalle.Emergencias.Contracts.Diana;

namespace Univalle.Emergencias.Api.Diana;

public sealed class LocationModule
{
    public Guid ModuleId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
public sealed class LocationFloor
{
    public Guid FloorId { get; set; }
    public Guid ModuleId { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
public sealed class SupportContact
{
    public Guid ContactId { get; set; }
    public string Name { get; set; } = "";
    public SupportContactKind Kind { get; set; }
    public string Phone { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
public sealed class LeaderAuthorization
{
    public Guid ModuleId { get; set; }
    public string ModuleCode { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
}

public sealed class Brigade
{
    public Guid ModuleId { get; set; }
    public Guid BrigadeId { get; set; }
    public string Name { get; set; } = "";
    public Guid LeaderUserId { get; set; }
    public bool IsActive { get; set; } = true;
    public List<BrigadeMembership> Members { get; set; } = [];
}
public sealed class ResponderProfile
{
    [System.ComponentModel.DataAnnotations.Key] public Guid UserId { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(100)] public string Specialty { get; set; } = "";
}

public sealed class BrigadeMembership
{
    public Guid BrigadeId { get; set; }
    public Guid UserId { get; set; }
    public string Specialty { get; set; } = "";
}
// Las asignaciones cerradas conservan el líder y los integrantes que tuvieron.
public sealed class BrigadeModuleAssignment
{
    public Guid AssignmentId { get; set; }
    public Guid BrigadeId { get; set; }
    public Guid ModuleId { get; set; }
    public Guid LeaderUserId { get; set; }
    public string MembersJson { get; set; } = "[]";
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
}
/// <summary>Ficha de accidentado (RF10, AL V5). La registra y actualiza el médico.</summary>
public sealed class InjuryRecord
{
    public Guid InjuryRecordId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid PhysicianUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string PatientName { get; set; } = "";
    /// <summary>Carrera del accidentado o «No aplica».</summary>
    public string Career { get; set; } = Univalle.Emergencias.Contracts.Medical.InjuryRecordLimits.NotApplicableCareer;
    public int Age { get; set; }
    public Univalle.Emergencias.Contracts.Medical.InjuryDamageLevel DamageLevel { get; set; }
    public string Injury { get; set; } = "";
    public string InjuryDescription { get; set; } = "";
    public Univalle.Emergencias.Contracts.Medical.InjuryCareType CareType { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}
