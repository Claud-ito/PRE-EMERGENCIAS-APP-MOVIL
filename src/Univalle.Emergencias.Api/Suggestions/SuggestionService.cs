using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Reports;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Suggestions;

namespace Univalle.Emergencias.Api.Suggestions;

/// <summary>
/// Ventana del buzón: abre con el cierre formal y termina a las seis horas o, si el encargado la cerró
/// antes, en ese momento. Lo que llegue después se rechaza.
/// </summary>
public static class SuggestionWindow
{
    public static DateTimeOffset WriteUntilUtc(DateTimeOffset closedAtUtc, DateTimeOffset? closedEarlyAtUtc = null)
    {
        var normal = closedAtUtc.ToUniversalTime().Add(SuggestionRules.MailboxDuration);
        return closedEarlyAtUtc is { } early && early.ToUniversalTime() < normal ? early.ToUniversalTime() : normal;
    }

    public static bool CanWrite(DateTimeOffset closedAtUtc, DateTimeOffset nowUtc, DateTimeOffset? closedEarlyAtUtc = null)
    {
        var closed = closedAtUtc.ToUniversalTime();
        var now = nowUtc.ToUniversalTime();
        return now >= closed && now < WriteUntilUtc(closed, closedEarlyAtUtc);
    }
}

public sealed record SuggestionWriteResult(SuggestionView? Value, string? ErrorCode, string? ErrorTitle = null);

public sealed record MailboxCloseResult(SuggestionThreadView? Value, int Status, string? ErrorCode, string? ErrorTitle);

public sealed class SuggestionService(
    AppDbContext db,
    ILocationCatalog locations,
    IServerClock clock,
    IAuditTrail audit,
    IncidentFinalReportService reports)
{
    public async Task<IReadOnlyList<ClosedIncidentOption>> ListClosedAsync(
        CancellationToken cancellationToken)
    {
        var incidents = await db.Incidents.AsNoTracking()
            .Where(x => x.Status == IncidentStatuses.Closed && x.ClosedAtUtc != null)
            .Select(x => new { x.IncidentId, x.ModuleId, x.FloorId, x.ClosedAtUtc })
            .ToListAsync(cancellationToken);
        var ids = incidents.Select(x => x.IncidentId).ToList();
        var early = await db.SuggestionMailboxClosures.AsNoTracking()
            .Where(x => ids.Contains(x.IncidentId))
            .ToDictionaryAsync(x => x.IncidentId, x => x.ClosedAtUtc, cancellationToken);
        var now = clock.UtcNow;
        var options = new List<ClosedIncidentOption>(incidents.Count);
        foreach (var incident in incidents.OrderByDescending(x => x.ClosedAtUtc))
        {
            var module = await locations.GetModuleAsync(incident.ModuleId, cancellationToken);
            var floor = await locations.GetFloorAsync(incident.FloorId, cancellationToken);
            var closedEarly = early.TryGetValue(incident.IncidentId, out var at) ? at : (DateTimeOffset?)null;
            options.Add(new ClosedIncidentOption(
                incident.IncidentId,
                module?.Name ?? "Módulo no disponible",
                floor?.Name ?? "Piso no disponible",
                incident.ClosedAtUtc!.Value,
                SuggestionWindow.WriteUntilUtc(incident.ClosedAtUtc.Value, closedEarly),
                SuggestionWindow.CanWrite(incident.ClosedAtUtc.Value, now, closedEarly)));
        }
        return options;
    }

    public async Task<SuggestionThreadView> ReadAsync(
        IncidentSnapshot incident, AuthenticatedUser actor, CancellationToken cancellationToken)
    {
        var closedAt = incident.ClosedAtUtc!.Value.ToUniversalTime();
        var suggestions = await db.IncidentSuggestions.AsNoTracking()
            .Where(x => x.IncidentId == incident.IncidentId)
            .Select(x => new SuggestionView(
                x.SuggestionId, x.IncidentId, x.AuthorUserId,
                x.Author.Username, x.Text, x.CreatedAtUtc))
            .ToListAsync(cancellationToken);
        suggestions = suggestions.OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.SuggestionId).ToList();
        var closure = await db.SuggestionMailboxClosures.AsNoTracking()
            .SingleOrDefaultAsync(x => x.IncidentId == incident.IncidentId, cancellationToken);
        var closedBy = closure is null ? null : await db.Users.AsNoTracking()
            .Where(x => x.UserId == closure.ClosedByUserId).Select(x => x.Username).SingleOrDefaultAsync(cancellationToken);
        var reportId = await db.IncidentFinalReports.AsNoTracking()
            .Where(x => x.IncidentId == incident.IncidentId).Select(x => (Guid?)x.ReportId).SingleOrDefaultAsync(cancellationToken);
        var writeUntil = SuggestionWindow.WriteUntilUtc(closedAt, closure?.ClosedAtUtc);
        var canWrite = SuggestionWindow.CanWrite(closedAt, clock.UtcNow, closure?.ClosedAtUtc);
        var canClose = canWrite && await IsAssignedCoordinatorAsync(incident.IncidentId, actor, cancellationToken);
        var message = canWrite
            ? "El buzón está abierto. Puedes enviar tu sugerencia."
            : closure is not null
                ? $"Buzón cerrado por {closedBy ?? "SySO/Mantenimiento"}. Ya no se aceptan sugerencias; la lectura continúa."
                : "Buzón cerrado: terminó el plazo de seis horas. Ya no se aceptan sugerencias; la lectura continúa.";
        return new SuggestionThreadView(
            incident.IncidentId, closedAt, writeUntil, canWrite, suggestions,
            closure is not null, closedBy, canClose, reportId, message);
    }

    public async Task<SuggestionWriteResult> WriteAsync(
        IncidentSnapshot incident, Guid authorUserId, string text,
        CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        var now = clock.UtcNow.ToUniversalTime();
        var closedEarly = await ClosedEarlyAtAsync(incident.IncidentId, cancellationToken);
        if (!SuggestionWindow.CanWrite(incident.ClosedAtUtc!.Value, now, closedEarly))
            return Closed(closedEarly);
        var author = await db.Users.AsNoTracking().SingleOrDefaultAsync(
            x => x.UserId == authorUserId && x.DeletedAtUtc == null, cancellationToken);
        if (author is null) return new(null, ApiErrorCodes.Unauthenticated);

        // La hora y el cierre anticipado se vuelven a leer justo antes de persistir para respetar el límite exacto.
        now = clock.UtcNow.ToUniversalTime();
        closedEarly = await ClosedEarlyAtAsync(incident.IncidentId, cancellationToken);
        if (!SuggestionWindow.CanWrite(incident.ClosedAtUtc.Value, now, closedEarly))
            return Closed(closedEarly);
        var suggestion = new IncidentSuggestion
        {
            SuggestionId = Guid.CreateVersion7(now),
            IncidentId = incident.IncidentId,
            AuthorUserId = authorUserId,
            Text = text,
            CreatedAtUtc = now
        };
        db.IncidentSuggestions.Add(suggestion);
        await audit.RecordAsync(new AuditWriteRequest(
            authorUserId, AuditActorKind.User, "suggestion.create",
            "IncidentSuggestion", suggestion.SuggestionId, incident.IncidentId),
            cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new(new SuggestionView(
            suggestion.SuggestionId, incident.IncidentId, authorUserId,
            author.Username, text, now), null);
    }

    /// <summary>
    /// Cierre anticipado del buzón por el SySO/Mantenimiento a cargo. Termina la recepción de sugerencias y
    /// crea el informe final único sin cambiar el cierre formal del incidente.
    /// </summary>
    public async Task<MailboxCloseResult> CloseMailboxAsync(
        IncidentSnapshot incident, AuthenticatedUser actor, CancellationToken cancellationToken)
    {
        if (!await IsAssignedCoordinatorAsync(incident.IncidentId, actor, cancellationToken))
            return new(null, 403, SuggestionErrorCodes.NotAssignedCoordinator,
                "Solo el SySO o Mantenimiento a cargo de este incidente puede cerrar el buzón.");
        var now = clock.UtcNow.ToUniversalTime();
        var closedEarly = await ClosedEarlyAtAsync(incident.IncidentId, cancellationToken);
        if (!SuggestionWindow.CanWrite(incident.ClosedAtUtc!.Value, now, closedEarly))
        {
            // El informe se asegura igual: puede faltar si el cierre ocurrió entre dos pasadas del worker.
            await reports.EnsureReportAsync(incident.IncidentId, cancellationToken);
            return new(null, 409, SuggestionErrorCodes.MailboxAlreadyClosed, "El buzón de este incidente ya está cerrado.");
        }
        db.SuggestionMailboxClosures.Add(new SuggestionMailboxClosure
        {
            IncidentId = incident.IncidentId,
            ClosedAtUtc = now,
            ClosedByUserId = actor.UserId
        });
        try
        {
            await audit.RecordAsync(new AuditWriteRequest(actor.UserId, AuditActorKind.User,
                "suggestion-mailbox.close", "Incident", incident.IncidentId, incident.IncidentId), cancellationToken);
        }
        catch (DbUpdateException ex) when (AccountValidation.IsDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return new(null, 409, SuggestionErrorCodes.MailboxAlreadyClosed, "El buzón de este incidente ya está cerrado.");
        }
        await reports.EnsureReportAsync(incident.IncidentId, cancellationToken);
        return new(await ReadAsync(incident, actor, cancellationToken), 200, null, null);
    }

    /// <summary>
    /// "SySO/Mantenimiento asignado": quien tiene (o tuvo al cerrar) la coordinación del incidente, incluido
    /// quien la recibió por relevo.
    /// </summary>
    private async Task<bool> IsAssignedCoordinatorAsync(Guid incidentId, AuthenticatedUser actor, CancellationToken ct)
    {
        if (actor.Role is not (UserRole.SySO or UserRole.Mantenimiento)
            || !actor.Permissions.Contains(PermissionCodes.CoordinateAssignedIncident)) return false;
        var coordinator = await db.Incidents.AsNoTracking().Where(x => x.IncidentId == incidentId)
            .Select(x => x.CurrentCoordinatorUserId).SingleOrDefaultAsync(ct);
        return coordinator == actor.UserId;
    }

    private Task<DateTimeOffset?> ClosedEarlyAtAsync(Guid incidentId, CancellationToken ct) =>
        db.SuggestionMailboxClosures.AsNoTracking().Where(x => x.IncidentId == incidentId)
            .Select(x => (DateTimeOffset?)x.ClosedAtUtc).SingleOrDefaultAsync(ct);

    private static SuggestionWriteResult Closed(DateTimeOffset? closedEarly) =>
        new(null, SuggestionErrorCodes.WindowClosed, closedEarly is null
            ? "El buzón está cerrado: terminó el plazo de seis horas para comentar."
            : "El buzón está cerrado: SySO/Mantenimiento lo cerró y ya no acepta sugerencias.");
}
