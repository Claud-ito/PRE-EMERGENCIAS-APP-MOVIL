using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Api.Medical;
using Univalle.Emergencias.Api.Suggestions;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Reports;
using Univalle.Emergencias.Contracts.Suggestions;

namespace Univalle.Emergencias.Api.Reports;

/// <summary>
/// Informe único del incidente (RF21, AL V5). Solo guarda los cuatro campos manuales; los datos
/// automáticos (incidente, ubicación, involucrados) se leen de sus registros fuente en cada consulta.
/// </summary>
public sealed class IncidentFinalReport
{
    public Guid ReportId { get; set; }
    /// <summary>Número correlativo del informe (No. 000001 en el PDF); único.</summary>
    public int Number { get; set; }
    public Guid IncidentId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? Description { get; set; }
    public string? Consequences { get; set; }
    public string? Cause { get; set; }
    public string? ActionsTaken { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }

    public bool HasManualContent =>
        !string.IsNullOrWhiteSpace(Description) || !string.IsNullOrWhiteSpace(Consequences)
        || !string.IsNullOrWhiteSpace(Cause) || !string.IsNullOrWhiteSpace(ActionsTaken);
}

public sealed class IncidentFinalReportConfiguration : IEntityTypeConfiguration<IncidentFinalReport>
{
    public void Configure(EntityTypeBuilder<IncidentFinalReport> e)
    {
        e.ToTable("IncidentFinalReports");
        e.HasKey(x => x.ReportId);
        e.Property(x => x.ReportId).ValueGeneratedNever();
        e.HasIndex(x => x.IncidentId).IsUnique();
        e.HasIndex(x => x.Number).IsUnique();
        e.Property(x => x.Description).HasMaxLength(IncidentFinalReportRules.ManualFieldMaxLength);
        e.Property(x => x.Consequences).HasMaxLength(IncidentFinalReportRules.ManualFieldMaxLength);
        e.Property(x => x.Cause).HasMaxLength(IncidentFinalReportRules.ManualFieldMaxLength);
        e.Property(x => x.ActionsTaken).HasMaxLength(IncidentFinalReportRules.ManualFieldMaxLength);
        e.Ignore(x => x.HasManualContent);
        e.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class IncidentFinalReportService(AppDbContext db, IServerClock clock, IAuditTrail audit)
{
    /// <summary>
    /// Crea el informe único de cada incidente cerrado cuyo buzón ya terminó: a las seis horas del cierre
    /// formal o antes, si el SySO/Mantenimiento asignado lo cerró. Es idempotente: los índices únicos por
    /// incidente y por número evitan duplicados entre el worker, las consultas y los reintentos.
    /// </summary>
    public async Task<int> EnsureDueReportsAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow.ToUniversalTime();
        // El filtro de fecha se aplica en memoria: el volumen es pequeño y así funciona en SQLite.
        var closed = await db.Incidents.AsNoTracking()
            .Where(x => x.Status == IncidentStatuses.Closed && x.ClosedAtUtc != null
                && !db.IncidentFinalReports.Any(r => r.IncidentId == x.IncidentId))
            .Select(x => new { x.IncidentId, x.ClosedAtUtc })
            .ToListAsync(ct);
        var ids = closed.Select(x => x.IncidentId).ToList();
        var early = (await db.SuggestionMailboxClosures.AsNoTracking()
            .Where(x => ids.Contains(x.IncidentId)).Select(x => x.IncidentId).ToListAsync(ct)).ToHashSet();
        var created = 0;
        foreach (var incident in closed.Where(x =>
                     early.Contains(x.IncidentId) || x.ClosedAtUtc!.Value + IncidentFinalReportRules.CreateAfterClosure <= now))
            if (await CreateAsync(incident.IncidentId, now, ct)) created++;
        return created;
    }

    /// <summary>Asegura el informe de un incidente cuyo buzón ya cerró; devuelve su identificador.</summary>
    public async Task<Guid?> EnsureReportAsync(Guid incidentId, CancellationToken ct = default)
    {
        var existing = await ReportIdAsync(incidentId, ct);
        if (existing is not null) return existing;
        var incident = await db.Incidents.AsNoTracking().Where(x => x.IncidentId == incidentId)
            .Select(x => new { x.Status, x.ClosedAtUtc }).SingleOrDefaultAsync(ct);
        if (incident is not { Status: IncidentStatuses.Closed, ClosedAtUtc: not null }) return null;
        var now = clock.UtcNow.ToUniversalTime();
        var mailboxClosed = incident.ClosedAtUtc.Value + IncidentFinalReportRules.CreateAfterClosure <= now
            || await db.SuggestionMailboxClosures.AnyAsync(x => x.IncidentId == incidentId, ct);
        if (!mailboxClosed) return null;
        await CreateAsync(incidentId, now, ct);
        return await ReportIdAsync(incidentId, ct);
    }

    private Task<Guid?> ReportIdAsync(Guid incidentId, CancellationToken ct) =>
        db.IncidentFinalReports.AsNoTracking().Where(x => x.IncidentId == incidentId)
            .Select(x => (Guid?)x.ReportId).SingleOrDefaultAsync(ct);

    private async Task<bool> CreateAsync(Guid incidentId, DateTimeOffset now, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (await db.IncidentFinalReports.AnyAsync(x => x.IncidentId == incidentId, ct)) return false;
            var number = (await db.IncidentFinalReports.MaxAsync(x => (int?)x.Number, ct) ?? 0) + 1;
            var report = new IncidentFinalReport
            {
                ReportId = Guid.CreateVersion7(now),
                Number = number,
                IncidentId = incidentId,
                CreatedAtUtc = now
            };
            db.IncidentFinalReports.Add(report);
            try
            {
                await audit.RecordAsync(new AuditWriteRequest(null, AuditActorKind.System,
                    "incident-report.create", "IncidentFinalReport", report.ReportId, incidentId), ct);
                return true;
            }
            catch (DbUpdateException ex) when (AccountValidation.IsDuplicate(ex))
            {
                // Otro proceso creó el informe o tomó el mismo número: se vuelve a comprobar.
                db.Entry(report).State = EntityState.Detached;
                foreach (var entry in db.ChangeTracker.Entries().Where(x => x.State == EntityState.Added).ToList())
                    entry.State = EntityState.Detached;
            }
        }
        return false;
    }
}

/// <summary>Crea los informes al vencer el buzón aunque nadie abra el apartado Incidentes.</summary>
public sealed class IncidentFinalReportWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<IncidentFinalReportWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IncidentFinalReportService>()
                    .EnsureDueReportsAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Fallo al crear informes finales pendientes.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>
/// Apartado Incidentes de SySO/Mantenimiento: fichas de informe, detalle y edición de los cuatro
/// campos manuales. No hay bloqueo de 24 horas ni otra fecha límite.
/// </summary>
[ApiController]
[Route(IncidentFinalReportRoutes.Base)]
[DianaAccess(PermissionCodes.ManageIncidentReports)]
public sealed class IncidentFinalReportsController(
    AppDbContext db,
    IncidentFinalReportService service,
    IServerClock clock,
    IAuditTrail audit) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid? incidentId = null, CancellationToken ct = default)
    {
        await service.EnsureDueReportsAsync(ct);
        var query = from report in db.IncidentFinalReports.AsNoTracking()
                    join incident in db.Incidents.AsNoTracking() on report.IncidentId equals incident.IncidentId
                    join module in db.Set<LocationModule>() on incident.ModuleId equals module.ModuleId into modules
                    from module in modules.DefaultIfEmpty()
                    join floor in db.Set<LocationFloor>() on incident.FloorId equals floor.FloorId into floors
                    from floor in floors.DefaultIfEmpty()
                    select new
                    {
                        report,
                        incident.OpenedAtUtc,
                        ModuleName = module == null ? null : module.Name,
                        FloorName = floor == null ? null : floor.Name
                    };
        if (incidentId is { } id) query = query.Where(x => x.report.IncidentId == id);
        var rows = await query.ToListAsync(ct);
        return Ok(rows
            .OrderByDescending(x => x.OpenedAtUtc).ThenBy(x => x.report.ReportId)
            .Select(x => new IncidentFinalReportCard(
                x.report.ReportId, x.report.IncidentId, x.OpenedAtUtc,
                x.ModuleName ?? "Módulo no disponible", x.FloorName ?? "Piso no disponible",
                x.report.CreatedAtUtc, x.report.UpdatedAtUtc, x.report.HasManualContent, x.report.Number))
            .ToArray());
    }

    /// <summary>Detalle completo del informe; también son los datos para el PDF.</summary>
    [HttpGet("{reportId:guid}")]
    public async Task<IActionResult> Get(Guid reportId, CancellationToken ct)
    {
        var report = await db.IncidentFinalReports.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ReportId == reportId, ct);
        return report is null ? NotFound() : Ok(await ToViewAsync(report, ct));
    }

    [HttpPut("{reportId:guid}")]
    public async Task<IActionResult> Update(Guid reportId, UpdateIncidentFinalReportRequest request, CancellationToken ct)
    {
        var fields = new[] { request.Description, request.Consequences, request.Cause, request.ActionsTaken };
        if (fields.Any(x => x is not null && x.Trim().Length > IncidentFinalReportRules.ManualFieldMaxLength))
        {
            var problem = new ProblemDetails
            {
                Status = 400,
                Title = $"Cada campo admite hasta {IncidentFinalReportRules.ManualFieldMaxLength} caracteres."
            };
            problem.Extensions["code"] = ApiErrorCodes.InvalidInput;
            return new ObjectResult(problem) { StatusCode = 400 };
        }
        var report = await db.IncidentFinalReports.SingleOrDefaultAsync(x => x.ReportId == reportId, ct);
        if (report is null) return NotFound();
        var actor = (AuthenticatedUser)HttpContext.Items[DianaAccessAttribute.ActorKey]!;
        report.Description = Clean(request.Description);
        report.Consequences = Clean(request.Consequences);
        report.Cause = Clean(request.Cause);
        report.ActionsTaken = Clean(request.ActionsTaken);
        report.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
        report.UpdatedByUserId = actor.UserId;
        await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
            "incident-report.update", "IncidentFinalReport", report.ReportId, report.IncidentId), ct);
        return Ok(await ToViewAsync(report, ct));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<IncidentFinalReportView> ToViewAsync(IncidentFinalReport report, CancellationToken ct)
    {
        var incident = await db.Incidents.AsNoTracking().SingleAsync(x => x.IncidentId == report.IncidentId, ct);
        var moduleName = await db.Set<LocationModule>().Where(x => x.ModuleId == incident.ModuleId)
            .Select(x => x.Name).SingleOrDefaultAsync(ct);
        var floorName = await db.Set<LocationFloor>().Where(x => x.FloorId == incident.FloorId)
            .Select(x => x.Name).SingleOrDefaultAsync(ct);
        var reporterName = await (from r in db.IncidentReports.AsNoTracking()
                                  join u in db.Users.AsNoTracking() on r.ReporterUserId equals u.UserId
                                  where r.IncidentId == report.IncidentId && r.IsInitial
                                  select u.Username).FirstOrDefaultAsync(ct);
        var updatedBy = report.UpdatedByUserId is { } updater
            ? await db.Users.Where(x => x.UserId == updater).Select(x => x.Username).SingleOrDefaultAsync(ct)
            : null;
        var persons = await InjuryRecordsController.SummariesAsync(db, report.IncidentId, ct);
        var referrals = await MedicalReferralsController.RecordViewsAsync(db, report.IncidentId, ct);
        var closedEarly = await db.SuggestionMailboxClosures.AsNoTracking()
            .Where(x => x.IncidentId == report.IncidentId).Select(x => (DateTimeOffset?)x.ClosedAtUtc).SingleOrDefaultAsync(ct);
        var suggestions = (await db.IncidentSuggestions.AsNoTracking()
                .Where(x => x.IncidentId == report.IncidentId)
                .Select(x => new SuggestionView(x.SuggestionId, x.IncidentId, x.AuthorUserId, x.Author.Username, x.Text, x.CreatedAtUtc))
                .ToListAsync(ct))
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.SuggestionId).ToArray();
        DateTimeOffset? mailboxClosedAt = incident.ClosedAtUtc is { } closedAt
            ? SuggestionWindow.WriteUntilUtc(closedAt, closedEarly)
            : null;
        return new IncidentFinalReportView(
            report.ReportId, report.IncidentId, IncidentFinalReportRules.InstitutionalContext,
            incident.Type, moduleName ?? "Módulo no disponible", floorName ?? "Piso no disponible",
            incident.OpenedAtUtc, incident.ClosedAtUtc, report.CreatedAtUtc, reporterName, persons,
            report.Description, report.Consequences, report.Cause, report.ActionsTaken,
            report.UpdatedAtUtc, updatedBy, clock.UtcNow,
            report.Number, mailboxClosedAt, closedEarly is not null, suggestions, referrals);
    }
}
