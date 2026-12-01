using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Medical;

namespace Univalle.Emergencias.Api.Medical;

/// <summary>
/// RF10 (AL V5): fichas de accidentados. El médico registra, consulta y actualiza la ficha completa;
/// SySO/Mantenimiento solo leen los cinco campos autorizados (nombre, edad, nivel de daño, lesión y
/// tipo de atención). La ficha imprimible se arma con los datos que corresponden a quien la pide.
/// </summary>
[ApiController]
[Route("api/v1/incidents/{incidentId:guid}")]
public sealed class InjuryRecordsController(AppDbContext db, IAuditTrail audit, IServerClock clock) : ControllerBase
{
    [HttpGet("injury-records")]
    [DianaAccess(PermissionCodes.RecordInjury, physician: true)]
    public async Task<IActionResult> List(Guid incidentId, CancellationToken ct)
    {
        if (!await IncidentExistsAsync(incidentId, ct)) return NotFound();
        var records = await db.Set<InjuryRecord>().AsNoTracking()
            .Where(x => x.IncidentId == incidentId).ToListAsync(ct);
        var names = await UsernamesAsync(records.SelectMany(x => new[] { x.PhysicianUserId, x.UpdatedByUserId ?? Guid.Empty }), ct);
        return Ok(records.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.InjuryRecordId)
            .Select(x => ToView(x, names)).ToArray());
    }

    [HttpGet("injury-records/{recordId:guid}")]
    [DianaAccess(PermissionCodes.RecordInjury, physician: true)]
    public async Task<IActionResult> Get(Guid incidentId, Guid recordId, CancellationToken ct)
    {
        var record = await db.Set<InjuryRecord>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.IncidentId == incidentId && x.InjuryRecordId == recordId, ct);
        if (record is null) return NotFound();
        var names = await UsernamesAsync([record.PhysicianUserId, record.UpdatedByUserId ?? Guid.Empty], ct);
        return Ok(ToView(record, names));
    }

    [HttpPost("injury-records")]
    [DianaAccess(PermissionCodes.RecordInjury, physician: true)]
    public async Task<IActionResult> Create(Guid incidentId, InjuryRecordInput input, CancellationToken ct)
    {
        if (!await IncidentExistsAsync(incidentId, ct)) return NotFound();
        var error = Validate(input);
        if (error is not null) return Fail(400, ApiErrorCodes.InvalidInput, error);
        var actor = Actor(DianaAccessAttribute.ActorKey);
        var now = clock.UtcNow.ToUniversalTime();
        var record = new InjuryRecord
        {
            InjuryRecordId = Guid.CreateVersion7(now),
            IncidentId = incidentId,
            PhysicianUserId = actor.UserId,
            CreatedAtUtc = now
        };
        Apply(record, input);
        db.Add(record);
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "injury-record.create", "InjuryRecord", record.InjuryRecordId, incidentId), ct);
        var names = await UsernamesAsync([actor.UserId], ct);
        return CreatedAtAction(nameof(Get), new { incidentId, recordId = record.InjuryRecordId }, ToView(record, names));
    }

    /// <summary>El médico puede corregir la ficha en cualquier momento; queda registrado quién y cuándo.</summary>
    [HttpPut("injury-records/{recordId:guid}")]
    [DianaAccess(PermissionCodes.RecordInjury, physician: true)]
    public async Task<IActionResult> Update(Guid incidentId, Guid recordId, InjuryRecordInput input, CancellationToken ct)
    {
        var record = await db.Set<InjuryRecord>()
            .SingleOrDefaultAsync(x => x.IncidentId == incidentId && x.InjuryRecordId == recordId, ct);
        if (record is null) return NotFound();
        var error = Validate(input);
        if (error is not null) return Fail(400, ApiErrorCodes.InvalidInput, error);
        var actor = Actor(DianaAccessAttribute.ActorKey);
        Apply(record, input);
        record.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
        record.UpdatedByUserId = actor.UserId;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "injury-record.update", "InjuryRecord", record.InjuryRecordId, incidentId), ct);
        var names = await UsernamesAsync([record.PhysicianUserId, actor.UserId], ct);
        return Ok(ToView(record, names));
    }

    /// <summary>SySO/Mantenimiento: solo los cinco campos autorizados.</summary>
    [HttpGet("injury-summaries")]
    [DianaAccess(PermissionCodes.ReadInjurySummary)]
    public async Task<IActionResult> Summaries(Guid incidentId, CancellationToken ct)
    {
        if (!await IncidentExistsAsync(incidentId, ct)) return NotFound();
        return Ok(await SummariesAsync(db, incidentId, ct));
    }

    /// <summary>
    /// Datos de la ficha imprimible (PDF). El médico recibe todos los campos; SySO/Mantenimiento
    /// reciben la versión restringida sin Carrera ni Descripción de lesión.
    /// </summary>
    [HttpGet("injury-records/{recordId:guid}/document")]
    [RequirePermission]
    public async Task<IActionResult> Document(Guid incidentId, Guid recordId, CancellationToken ct)
    {
        var actor = Actor(RequirePermissionAttribute.ActorKey);
        var full = DianaAccessAttribute.Allows(actor, PermissionCodes.RecordInjury, physician: true);
        var restricted = DianaAccessAttribute.Allows(actor, PermissionCodes.ReadInjurySummary, physician: false);
        if (!full && !restricted)
            return Fail(403, ApiErrorCodes.Forbidden, "Tu cuenta no está autorizada para ver esta ficha.");

        var row = await (from record in db.Set<InjuryRecord>().AsNoTracking()
                         join incident in db.Incidents.AsNoTracking() on record.IncidentId equals incident.IncidentId
                         join module in db.Set<LocationModule>() on incident.ModuleId equals module.ModuleId into modules
                         from module in modules.DefaultIfEmpty()
                         join floor in db.Set<LocationFloor>() on incident.FloorId equals floor.FloorId into floors
                         from floor in floors.DefaultIfEmpty()
                         where record.IncidentId == incidentId && record.InjuryRecordId == recordId
                         select new
                         {
                             record,
                             incident.Type,
                             incident.OpenedAtUtc,
                             ModuleName = module == null ? null : module.Name,
                             FloorName = floor == null ? null : floor.Name
                         }).SingleOrDefaultAsync(ct);
        if (row is null)
            return Fail(404, ApiErrorCodes.NotFound, "La ficha no existe en este incidente. Actualiza la lista y vuelve a intentarlo.");
        var names = await UsernamesAsync([row.record.PhysicianUserId], ct);
        var r = row.record;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            full ? "injury-record.document" : "injury-record.document-restricted",
            "InjuryRecord", r.InjuryRecordId, incidentId), ct);
        return Ok(new InjuryRecordDocument(
            r.InjuryRecordId, r.IncidentId, row.Type,
            row.ModuleName ?? "Módulo no disponible", row.FloorName ?? "Piso no disponible", row.OpenedAtUtc,
            r.PatientName, full ? r.Career : null, r.Age, r.DamageLevel, r.Injury,
            full ? r.InjuryDescription : null, r.CareType,
            names.GetValueOrDefault(r.PhysicianUserId), r.CreatedAtUtc, r.UpdatedAtUtc,
            clock.UtcNow, !full));
    }

    internal static async Task<InjuryRecordSummaryView[]> SummariesAsync(
        AppDbContext db, Guid incidentId, CancellationToken ct)
    {
        var records = await db.Set<InjuryRecord>().AsNoTracking()
            .Where(x => x.IncidentId == incidentId).ToListAsync(ct);
        return records.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.InjuryRecordId)
            .Select(x => new InjuryRecordSummaryView(
                x.InjuryRecordId, x.PatientName, x.Age, x.DamageLevel, x.Injury, x.CareType))
            .ToArray();
    }

    internal static string? Validate(InjuryRecordInput input)
    {
        if (string.IsNullOrWhiteSpace(input.PatientName)) return "Indica el nombre del accidentado.";
        if (input.PatientName.Trim().Length > InjuryRecordLimits.NameMaxLength) return "El nombre es demasiado largo.";
        if (input.Career is { } career && career.Trim().Length > InjuryRecordLimits.CareerMaxLength)
            return "La carrera es demasiado larga.";
        if (input.Age is not { } age || age < InjuryRecordLimits.MinAge || age > InjuryRecordLimits.MaxAge)
            return $"Indica una edad entre {InjuryRecordLimits.MinAge} y {InjuryRecordLimits.MaxAge}.";
        if (input.DamageLevel is not { } level || !Enum.IsDefined(level))
            return "Selecciona el nivel de daño: Leve, Medio grave o Grave.";
        if (string.IsNullOrWhiteSpace(input.Injury)) return "Indica la lesión.";
        if (input.Injury.Trim().Length > InjuryRecordLimits.InjuryMaxLength) return "La lesión es demasiado larga.";
        if (string.IsNullOrWhiteSpace(input.InjuryDescription)) return "Describe la lesión.";
        if (input.InjuryDescription.Trim().Length > InjuryRecordLimits.DescriptionMaxLength)
            return "La descripción de la lesión es demasiado larga.";
        if (input.CareType is not { } care || !Enum.IsDefined(care))
            return "Selecciona el tipo de atención: Externa o Interna.";
        return null;
    }

    private static void Apply(InjuryRecord record, InjuryRecordInput input)
    {
        record.PatientName = input.PatientName!.Trim();
        record.Career = string.IsNullOrWhiteSpace(input.Career)
            ? InjuryRecordLimits.NotApplicableCareer
            : input.Career.Trim();
        record.Age = input.Age!.Value;
        record.DamageLevel = input.DamageLevel!.Value;
        record.Injury = input.Injury!.Trim();
        record.InjuryDescription = input.InjuryDescription!.Trim();
        record.CareType = input.CareType!.Value;
    }

    /// <summary>Usa el lector de incidentes de AL-01 (contrato compartido), igual que el resto de módulos.</summary>
    private async Task<bool> IncidentExistsAsync(Guid incidentId, CancellationToken ct)
    {
        var incidents = HttpContext.RequestServices.GetService<IIncidentReader>()
            ?? throw new InvalidOperationException("IIncidentReader no está registrado.");
        return incidentId != Guid.Empty && await incidents.GetByIdAsync(incidentId, ct) is not null;
    }

    private async Task<Dictionary<Guid, string>> UsernamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Where(x => x != Guid.Empty).Distinct().ToList();
        return await db.Users.AsNoTracking().Where(x => list.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.Username, ct);
    }

    private static InjuryRecordView ToView(InjuryRecord x, IReadOnlyDictionary<Guid, string> names) =>
        new(x.InjuryRecordId, x.IncidentId, x.PatientName, x.Career, x.Age, x.DamageLevel, x.Injury,
            x.InjuryDescription, x.CareType, x.PhysicianUserId, names.GetValueOrDefault(x.PhysicianUserId),
            x.CreatedAtUtc, x.UpdatedAtUtc,
            x.UpdatedByUserId is { } updater ? names.GetValueOrDefault(updater) : null);

    private AuthenticatedUser Actor(string key) => (AuthenticatedUser)HttpContext.Items[key]!;

    private static ObjectResult Fail(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
