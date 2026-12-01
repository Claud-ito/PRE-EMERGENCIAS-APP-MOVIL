using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Notifications;

namespace Univalle.Emergencias.Api.Coordination;

public sealed class CalloutService(AppDbContext db, IBrigadeLeaderLookup leaders,
    INotificationSender notifications, IServerClock clock, IAuditTrail audit, IConfiguration? configuration = null)
{
    internal static async Task<string> DescribeAsync(AppDbContext db, Incident incident, CancellationToken ct)
    {
        var place = await db.Set<Diana.LocationModule>().Where(x => x.ModuleId == incident.ModuleId).Select(x => x.Name).SingleOrDefaultAsync(ct);
        var floor = await db.Set<Diana.LocationFloor>().Where(x => x.FloorId == incident.FloorId).Select(x => x.Name).SingleOrDefaultAsync(ct);
        var type = incident.Type == IncidentType.Incendio ? "Incendio" : "Primeros auxilios";
        return $"{type} en {place ?? incident.ModuleId.ToString()}, piso {floor ?? incident.FloorId.ToString()}. Caso {incident.IncidentId}.";
    }

    internal static async Task NotifyMembersAsync(AppDbContext db, INotificationSender sender, Callout call,
        ModuleLeader leader, string message, DateTimeOffset now, CancellationToken ct)
    {
        var claimed = await db.Callouts.Where(x => x.IncidentId == call.IncidentId && x.ModuleId == call.ModuleId &&
            x.MembersNotifiedAtUtc == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.MembersNotifiedAtUtc, now), ct);
        if (claimed == 0) return;
        foreach (var member in leader.Members.Select(m => m.UserId).Distinct())
            await sender.RegisterAndSendAsync(new(Guid.NewGuid(), call.IncidentId, "incident.members", member,
                $"Atender: {message}", call.ModuleId), ct);
    }

    public async Task<bool> RegisterAsync(Guid incidentId, Guid? manualActor, CancellationToken ct, Guid? requestedModule = null)
    {
        var incident = await db.Incidents.SingleOrDefaultAsync(x => x.IncidentId == incidentId, ct);
        if (incident is null || incident.Status != IncidentStatuses.Active) return false;
        if (manualActor.HasValue && incident.CurrentCoordinatorUserId != manualActor)
            throw new UnauthorizedAccessException();
        var now = clock.UtcNow.ToUniversalTime();
        if (manualActor is null && (incident.InitialAlertRecipientUserId is null ||
            incident.AutoDueAtUtc is null || incident.AutoDueAtUtc > now.UtcDateTime)) return false;
        var module = requestedModule ?? incident.ModuleId;
        var expansion = module != incident.ModuleId;
        var existing = db.Callouts.Where(x => x.IncidentId == incidentId);
        if (await existing.AnyAsync(x => x.ModuleId == module, ct)) return false;
        if (expansion && (manualActor is null || !await existing.AnyAsync(x => x.ModuleId == incident.ModuleId, ct)))
            return false;

        await using var transaction = await db.Database.BeginTransactionAsync(db.Database.IsSqlServer() ? System.Data.IsolationLevel.RepeatableRead : System.Data.IsolationLevel.Serializable, ct);
        // Reserve the incident before inserting the callout. A competing request uses the same stamp.
        incident.ConcurrencyStamp = Guid.NewGuid();
        if (!expansion) incident.AutoDueAtUtc = null;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
        var leader = await leaders.GetCurrentLeaderAsync(module, now, ct);
        if (leader is null || leader.ModuleId != module)
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return false;
        }
        var call = new Callout { IncidentId = incidentId, SenderUserId = manualActor,
            ModuleId = module, BrigadeId = leader.BrigadeId, ResponsibleUserId = incident.CurrentCoordinatorUserId,
            RecipientUserId = leader.UserId, Channel = manualActor.HasValue ? "Manual" : "AUTO",
            OccurredAtUtc = now };
        db.Callouts.Add(call);
        var specialties = configuration?.GetSection("Diana:BrigadeSpecialties").Get<string[]>() ?? [];
        foreach (var specialty in specialties.Concat(leader.Members.Select(x => x.Specialty)).Distinct())
            db.Add(new SpecialtyResult { IncidentId = incidentId, ModuleId = module, Specialty = specialty });
        await db.SaveChangesAsync(ct);
        var leaderAuto = await db.AutoPreferences.AnyAsync(x => x.CoordinatorUserId == leader.UserId && x.Enabled, ct);
        var message = await DescribeAsync(db, incident, ct);
        var details = await db.IncidentReports.Where(x => x.IncidentId == incidentId && x.IsInitial)
            .Select(x => x.Details).SingleOrDefaultAsync(ct);
        var leaderMessage = string.IsNullOrWhiteSpace(details) ? message : $"{message} {details}";
        await notifications.RegisterAndSendAsync(new NotificationRequest(
                Guid.NewGuid(), incidentId, manualActor.HasValue ? "incident.manual" : "incident.auto", leader.UserId, leaderMessage, module, leaderAuto), ct);
        if (leaderAuto) await NotifyMembersAsync(db, notifications, call, leader, message, now, ct);
        await audit.RecordAsync(new AuditWriteRequest(
            manualActor, manualActor.HasValue ? AuditActorKind.User : AuditActorKind.System,
            manualActor.HasValue ? "incident.callout.manual" : "incident.callout.auto",
            "Callout", incidentId, incidentId,
            System.Text.Json.JsonSerializer.Serialize(new { ModuleId = module, leader.BrigadeId, RecipientUserId = leader.UserId })), ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}

public sealed class AutoWorker(IServiceScopeFactory scopes, ILogger<AutoWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = scope.ServiceProvider.GetRequiredService<IServerClock>().UtcNow.UtcDateTime;
                var ids = await db.Incidents.AsNoTracking().Where(x => x.AutoDueAtUtc <= now &&
                    x.Status == IncidentStatuses.Active && x.InitialAlertState == InitialAlertStates.Dispatched && x.InitialAlertRecipientUserId != null)
                    .Select(x => x.IncidentId).ToListAsync(stoppingToken);
                foreach (var id in ids)
                {
                    try
                    {
                        using var item = scopes.CreateScope();
                        await item.ServiceProvider.GetRequiredService<CalloutService>()
                            .RegisterAsync(id, null, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        log.LogWarning(ex, "Error de AUTO para el incidente {IncidentId}", id);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(ex, "Error al recuperar las convocatorias pendientes");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
