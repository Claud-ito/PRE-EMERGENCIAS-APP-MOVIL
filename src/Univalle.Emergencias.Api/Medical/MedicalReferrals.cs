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
using Univalle.Emergencias.Contracts.Medical;

namespace Univalle.Emergencias.Api.Medical;

/// <summary>RF14: una llamada del médico a un centro externo por una persona atendida.</summary>
public sealed class MedicalReferral
{
    public Guid ReferralId { get; set; }
    public Guid IncidentId { get; set; }
    public Guid InjuryRecordId { get; set; }
    public string CenterName { get; set; } = "";
    public string Responsible { get; set; } = "";
    public string? CenterPhone { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset ContactedAtUtc { get; set; }
    public Guid CalledByUserId { get; set; }
    public DateTimeOffset RecordedAtUtc { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

public sealed class MedicalReferralConfiguration : IEntityTypeConfiguration<MedicalReferral>
{
    public void Configure(EntityTypeBuilder<MedicalReferral> e)
    {
        e.ToTable("MedicalReferrals");
        e.HasKey(x => x.ReferralId);
        e.Property(x => x.ReferralId).ValueGeneratedNever();
        e.Property(x => x.CenterName).HasMaxLength(MedicalReferralLimits.CenterMaxLength).IsRequired();
        e.Property(x => x.Responsible).HasMaxLength(MedicalReferralLimits.ResponsibleMaxLength).IsRequired();
        e.Property(x => x.CenterPhone).HasMaxLength(MedicalReferralLimits.PhoneMaxLength);
        e.Property(x => x.Notes).HasMaxLength(MedicalReferralLimits.NotesMaxLength);
        e.HasIndex(x => new { x.IncidentId, x.InjuryRecordId, x.ContactedAtUtc });
        e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<InjuryRecord>().WithMany().HasForeignKey(x => x.InjuryRecordId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CalledByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// RF14: el médico registra la derivación de cada persona (llamadas al centro externo). La llamada la hace
/// siempre la persona; el sistema solo deja constancia. SySO/Mantenimiento consultan la constancia con el
/// resumen clínico autorizado, nunca la ficha completa.
/// </summary>
[ApiController]
[Route("api/v1/incidents/{incidentId:guid}")]
public sealed class MedicalReferralsController(AppDbContext db, IAuditTrail audit, IServerClock clock) : ControllerBase
{
    [HttpGet("injury-records/{recordId:guid}/referrals")]
    [RequirePermission]
    public async Task<IActionResult> ListForRecord(Guid incidentId, Guid recordId, CancellationToken ct)
    {
        if (!CanRead(out var denied)) return denied!;
        if (!await db.Set<InjuryRecord>().AnyAsync(x => x.IncidentId == incidentId && x.InjuryRecordId == recordId, ct))
            return Fail(404, ApiErrorCodes.NotFound, "La ficha no existe en este incidente.");
        var rows = await db.Set<MedicalReferral>().AsNoTracking()
            .Where(x => x.IncidentId == incidentId && x.InjuryRecordId == recordId).ToListAsync(ct);
        return Ok(await ViewsAsync(rows, ct));
    }

    [HttpGet("medical-referrals")]
    [RequirePermission]
    public async Task<IActionResult> ListForIncident(Guid incidentId, CancellationToken ct)
    {
        if (!CanRead(out var denied)) return denied!;
        if (!await db.Incidents.AnyAsync(x => x.IncidentId == incidentId, ct))
            return Fail(404, ApiErrorCodes.NotFound, "El incidente no existe.");
        return Ok(await RecordViewsAsync(db, incidentId, ct));
    }

    [HttpPost("injury-records/{recordId:guid}/referrals")]
    [DianaAccess(PermissionCodes.RecordInjury, physician: true)]
    public async Task<IActionResult> Create(Guid incidentId, Guid recordId, MedicalReferralInput input, CancellationToken ct)
    {
        var (record, openedAt, problem) = await LoadRecordAsync(incidentId, recordId, ct);
        if (problem is not null) return problem;
        var now = clock.UtcNow.ToUniversalTime();
        var error = Validate(input, openedAt, now);
        if (error is not null) return Fail(400, ApiErrorCodes.InvalidInput, error);
        var actor = (AuthenticatedUser)HttpContext.Items[DianaAccessAttribute.ActorKey]!;
        var referral = new MedicalReferral
        {
            ReferralId = Guid.CreateVersion7(now),
            IncidentId = incidentId,
            InjuryRecordId = record!.InjuryRecordId,
            CalledByUserId = actor.UserId,
            RecordedAtUtc = now
        };
        Apply(referral, input, now);
        db.Set<MedicalReferral>().Add(referral);
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "medical-referral.create", "MedicalReferral", referral.ReferralId, incidentId), ct);
        return Created(MedicalReferralRoutes.Referral(incidentId, recordId, referral.ReferralId),
            (await ViewsAsync([referral], ct))[0]);
    }

    [HttpPut("injury-records/{recordId:guid}/referrals/{referralId:guid}")]
    [DianaAccess(PermissionCodes.RecordInjury, physician: true)]
    public async Task<IActionResult> Update(Guid incidentId, Guid recordId, Guid referralId,
        MedicalReferralInput input, CancellationToken ct)
    {
        var (_, openedAt, problem) = await LoadRecordAsync(incidentId, recordId, ct);
        if (problem is not null) return problem;
        var referral = await db.Set<MedicalReferral>().SingleOrDefaultAsync(x =>
            x.ReferralId == referralId && x.IncidentId == incidentId && x.InjuryRecordId == recordId, ct);
        if (referral is null) return Fail(404, ApiErrorCodes.NotFound, "La llamada no existe para esta persona.");
        var now = clock.UtcNow.ToUniversalTime();
        var error = Validate(input, openedAt, now);
        if (error is not null) return Fail(400, ApiErrorCodes.InvalidInput, error);
        var actor = (AuthenticatedUser)HttpContext.Items[DianaAccessAttribute.ActorKey]!;
        Apply(referral, input, now);
        referral.UpdatedAtUtc = now;
        referral.UpdatedByUserId = actor.UserId;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "medical-referral.update", "MedicalReferral", referral.ReferralId, incidentId), ct);
        return Ok((await ViewsAsync([referral], ct))[0]);
    }

    /// <summary>Constancia por persona; la usa también el informe final como dato de solo lectura.</summary>
    internal static async Task<MedicalReferralRecordView[]> RecordViewsAsync(AppDbContext db, Guid incidentId, CancellationToken ct)
    {
        var people = await InjuryRecordsController.SummariesAsync(db, incidentId, ct);
        var careTypes = await db.Set<InjuryRecord>().AsNoTracking().Where(x => x.IncidentId == incidentId)
            .ToDictionaryAsync(x => x.InjuryRecordId, x => x.CareType, ct);
        var referrals = await db.Set<MedicalReferral>().AsNoTracking().Where(x => x.IncidentId == incidentId).ToListAsync(ct);
        var views = await ViewsAsync(db, referrals, ct);
        return people.Select(p => new MedicalReferralRecordView(p,
                careTypes.GetValueOrDefault(p.InjuryRecordId) == InjuryCareType.Externa,
                views.Where(v => v.InjuryRecordId == p.InjuryRecordId).ToArray()))
            .ToArray();
    }

    private bool CanRead(out ObjectResult? denied)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
        var allowed = DianaAccessAttribute.Allows(actor, PermissionCodes.RecordInjury, physician: true)
            || DianaAccessAttribute.Allows(actor, PermissionCodes.ReadInjurySummary, physician: false);
        denied = allowed ? null : Fail(403, ApiErrorCodes.Forbidden, "Solo el médico y SySO/Mantenimiento consultan las derivaciones.");
        return allowed;
    }

    private async Task<(InjuryRecord? Record, DateTimeOffset OpenedAt, ObjectResult? Problem)> LoadRecordAsync(
        Guid incidentId, Guid recordId, CancellationToken ct)
    {
        var row = await (from record in db.Set<InjuryRecord>().AsNoTracking()
                         join incident in db.Incidents.AsNoTracking() on record.IncidentId equals incident.IncidentId
                         where record.IncidentId == incidentId && record.InjuryRecordId == recordId
                         select new { record, incident.OpenedAtUtc }).SingleOrDefaultAsync(ct);
        if (row is null) return (null, default, Fail(404, ApiErrorCodes.NotFound, "La ficha no existe en este incidente."));
        if (row.record.CareType != InjuryCareType.Externa)
            return (null, default, Fail(409, MedicalReferralErrorCodes.RecordIsInternalCare,
                "La ficha indica atención Interna. Cámbiala a Externa antes de registrar la derivación."));
        return (row.record, row.OpenedAtUtc, null);
    }

    internal static string? Validate(MedicalReferralInput input, DateTimeOffset openedAtUtc, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(input.CenterName)) return "Indica el centro médico al que llamaste.";
        if (input.CenterName.Trim().Length > MedicalReferralLimits.CenterMaxLength) return "El nombre del centro es demasiado largo.";
        if (string.IsNullOrWhiteSpace(input.Responsible)) return "Indica la persona del centro que recibió el caso.";
        if (input.Responsible.Trim().Length > MedicalReferralLimits.ResponsibleMaxLength) return "El nombre del responsable es demasiado largo.";
        if (input.CenterPhone is { } phone && phone.Trim().Length > MedicalReferralLimits.PhoneMaxLength) return "El teléfono es demasiado largo.";
        if (input.Notes is { } notes && notes.Trim().Length > MedicalReferralLimits.NotesMaxLength)
            return $"Las notas admiten hasta {MedicalReferralLimits.NotesMaxLength} caracteres.";
        if (input.ContactedAtUtc is { } at)
        {
            if (at.ToUniversalTime() > nowUtc.AddMinutes(2)) return "La hora de la llamada no puede ser futura.";
            if (at.ToUniversalTime() < openedAtUtc.ToUniversalTime()) return "La hora de la llamada es anterior al inicio del incidente.";
        }
        return null;
    }

    private static void Apply(MedicalReferral referral, MedicalReferralInput input, DateTimeOffset now)
    {
        referral.CenterName = input.CenterName!.Trim();
        referral.Responsible = input.Responsible!.Trim();
        referral.CenterPhone = string.IsNullOrWhiteSpace(input.CenterPhone) ? null : input.CenterPhone.Trim();
        referral.Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        referral.ContactedAtUtc = (input.ContactedAtUtc ?? now).ToUniversalTime();
    }

    private Task<MedicalReferralView[]> ViewsAsync(IReadOnlyCollection<MedicalReferral> rows, CancellationToken ct) =>
        ViewsAsync(db, rows, ct);

    private static async Task<MedicalReferralView[]> ViewsAsync(AppDbContext db, IReadOnlyCollection<MedicalReferral> rows, CancellationToken ct)
    {
        var ids = rows.Select(x => x.CalledByUserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(x => ids.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.Username, ct);
        return rows.OrderBy(x => x.ContactedAtUtc).ThenBy(x => x.ReferralId)
            .Select(x => new MedicalReferralView(x.ReferralId, x.IncidentId, x.InjuryRecordId, x.CenterName,
                x.Responsible, x.CenterPhone, x.Notes, x.ContactedAtUtc, x.CalledByUserId,
                names.GetValueOrDefault(x.CalledByUserId), x.RecordedAtUtc, x.UpdatedAtUtc))
            .ToArray();
    }

    private static ObjectResult Fail(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
