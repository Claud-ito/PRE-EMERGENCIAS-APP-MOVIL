using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Univalle.Emergencias.Api.Coordination;

public sealed class AutoPreference
{
    [Key] public Guid CoordinatorUserId { get; set; }
    public bool Enabled { get; set; }
}

public sealed class Callout
{
    public Guid ModuleId { get; set; }
    public Guid BrigadeId { get; set; }
    public DateTimeOffset? MembersNotifiedAtUtc { get; set; }
    public Guid? ResponsibleUserId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid? SenderUserId { get; set; }
    public Guid RecipientUserId { get; set; }
    [MaxLength(16)] public string Channel { get; set; } = "";
    public DateTimeOffset OccurredAtUtc { get; set; }
}


public sealed class SpecialtyResult
{
    public Guid IncidentId { get; set; }
    public Guid ModuleId { get; set; }
    [MaxLength(100)] public string Specialty { get; set; } = "";
    [MaxLength(40)] public string Result { get; set; } = "Pendiente";
    public Guid? ActorId { get; set; }
    public DateTimeOffset? RecordedAtUtc { get; set; }
}

public sealed class Handoff
{
    public Guid Id { get; set; }
    public Guid IncidentId { get; set; }
    public Guid FromUserId { get; set; }
    public Guid ToUserId { get; set; }
    public DateTimeOffset ProposedAtUtc { get; set; }
    public DateTimeOffset? AcceptedAtUtc { get; set; }
}
