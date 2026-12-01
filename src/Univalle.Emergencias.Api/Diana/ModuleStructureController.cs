using System.ComponentModel.DataAnnotations;
using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Diana;

public sealed record LeaderEmail([param: Required, EmailAddress, MaxLength(254)] string Email);
public sealed record StructureInput([param: Required, MaxLength(150)] string ModuleName,
    [param: MaxLength(150)] string? BrigadeName = null, string[]? Floors = null, string? ModuleCode = null, [param: Range(1, 1000)] int? FloorCount = null);

[ApiController, Route("api/v1/structure"), RequirePermission]
public sealed class ModuleStructureController(AppDbContext db, IAuditTrail audit, IConfiguration config, Contracts.Common.IServerClock clock) : ControllerBase
{
    private AuthenticatedUser Actor => (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
    private IQueryable<AuthorizedEmail> Authorizations(bool forUpdate) =>
        forUpdate && db.Database.IsSqlServer()
            ? db.AuthorizedEmails.FromSqlRaw("SELECT * FROM AuthorizedEmails WITH (UPDLOCK)")
            : db.AuthorizedEmails;
    private IQueryable<AuthorizedEmail> MyAuthorization(bool forUpdate = false) =>
        from grant in Authorizations(forUpdate)
        join user in db.Users on grant.NormalizedEmail equals user.NormalizedEmail
        where user.UserId == Actor.UserId && user.DeletedAtUtc == null && user.Role == UserRole.LiderBrigada &&
            user.EmailVerifiedAtUtc != null && ("," + grant.Roles + ",").Contains(",LiderBrigada,")
        select grant;

    private Task<Guid> NewModuleIdAsync(CancellationToken ct) => db.Database.IsSqlServer()
        ? db.Database.SqlQueryRaw<Guid>("SELECT NEWID() AS [Value]").SingleAsync(ct)
        : Task.FromResult(Guid.NewGuid());

    [HttpPut("authorizations/{code}"), DianaAccess(PermissionCodes.ManageBrigades)]
    public async Task<IActionResult> Authorize(string code, LeaderEmail input, CancellationToken ct)
    {
        code = code.Trim().ToUpperInvariant();
        var email = input.Email.Trim().ToUpperInvariant();
        if (code.Length is 0 or > 30 || !new EmailAddressAttribute().IsValid(email)) return BadRequest();
        var domains = config.GetSection("Registration:InstitutionalEmailDomains").Get<string[]>() ?? [];
        if (domains.Length == 0) return Problem("Configura los dominios institucionales autorizados.", statusCode: 503);
        if (!domains.Contains(email.Split('@').Last(), StringComparer.OrdinalIgnoreCase)) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var grant = await Authorizations(true).SingleOrDefaultAsync(x => x.LeaderModuleCode == code, ct);
        var emailRow = await Authorizations(true).SingleOrDefaultAsync(x => x.NormalizedEmail == email, ct);
        if (emailRow?.LeaderModuleCode is { } assigned && assigned != code) return Conflict();
        var module = await db.Set<LocationModule>().SingleOrDefaultAsync(x => x.Code == code, ct);
        var moduleId = grant?.ModuleId ?? module?.ModuleId ?? await NewModuleIdAsync(ct);
        if (emailRow?.ModuleId is { } linked && linked != moduleId) return Conflict();
        var now = clock.UtcNow;
        if (grant != null && grant != emailRow)
        {
            grant.SetRoles(grant.GetRoles().Where(r => r != UserRole.LiderBrigada));
            grant.ModuleId = null;
            grant.BrigadeId = null;
            grant.LeaderModuleCode = null;
            var former = await db.Users.Include(x => x.Sessions).SingleOrDefaultAsync(x =>
                x.NormalizedEmail == grant.NormalizedEmail && x.Role == UserRole.LiderBrigada && x.DeletedAtUtc == null, ct);
            if (former != null) AuthorizedEmailsController.RevokeAdministrativeRole(former, now);
            await BrigadeAssignmentHistory.CloseAsync(db, moduleId, now, ct);
            await db.SaveChangesAsync(ct);
        }
        if (emailRow == null)
        {
            emailRow = new() { AuthorizedEmailId = Guid.NewGuid(), Email = input.Email.Trim(), NormalizedEmail = email,
                CreatedAtUtc = now, CreatedByUserId = Actor.UserId };
            db.AuthorizedEmails.Add(emailRow);
        }
        emailRow.SetRoles(emailRow.GetRoles().Append(UserRole.LiderBrigada));
        emailRow.LeaderModuleCode = code;
        emailRow.ModuleId = moduleId;
        emailRow.BrigadeId = await db.Set<Brigade>().Where(x => x.ModuleId == moduleId).Select(x => (Guid?)x.BrigadeId).SingleOrDefaultAsync(ct);
        emailRow.UpdatedAtUtc = now;
        emailRow.UpdatedByUserId = Actor.UserId;
        var result = await Save("brigade.leader.authorize", moduleId, ct);
        var verified = await db.Users.SingleOrDefaultAsync(x => x.NormalizedEmail == email && x.EmailVerifiedAtUtc != null &&
            x.Role == UserRole.LiderBrigada && x.DeletedAtUtc == null, ct);
        if (result is NoContentResult && verified != null)
            await new ConfirmedBrigadeLeader(db, clock).RecordAsync(verified.UserId, ct);
        if (result is NoContentResult) await tx.CommitAsync(ct);
        return result;
    }

    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var grant = await MyAuthorization().SingleOrDefaultAsync(ct);
        if (grant is null) return StatusCode(403);
        var module = await db.Set<LocationModule>().SingleOrDefaultAsync(x => x.ModuleId == grant.ModuleId, ct);
        var brigade = await db.Set<Brigade>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.ModuleId == grant.ModuleId, ct);
        var floors = await db.Set<LocationFloor>().Where(x => x.ModuleId == grant.ModuleId && x.IsActive).OrderBy(x => x.Name).ToListAsync(ct);
        var tasks = await (from result in db.Set<Coordination.SpecialtyResult>()
            join incident in db.Incidents on result.IncidentId equals incident.IncidentId
            where result.ModuleId == grant.ModuleId && incident.Status == Contracts.Incidents.IncidentStatuses.Active
            select result).ToListAsync(ct);
        var members = await (from member in db.Set<BrigadeMembership>()
            join team in db.Set<Brigade>() on member.BrigadeId equals team.BrigadeId
            join user in db.Users on member.UserId equals user.UserId into accounts
            from user in accounts.DefaultIfEmpty()
            where team.ModuleId == grant.ModuleId && user != null && user.DeletedAtUtc == null && user.Role == UserRole.Brigadista
            select new { member.UserId, DisplayName = user == null ? "Cuenta eliminada" : user.Username, member.Specialty }).ToListAsync(ct);
        return Ok(new { tasks, members, grant.ModuleId, ModuleCode = grant.LeaderModuleCode ?? "", module, floors,
            brigade = brigade is null ? null : new { brigade.BrigadeId, brigade.Name, leaderUserId = Actor.UserId } });
    }

    [HttpPost("mine")]
    public async Task<IActionResult> Initialize(StructureInput input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var grant = await MyAuthorization(true).SingleOrDefaultAsync(ct);
        if (grant is null) return StatusCode(403);
        if (await db.Set<LocationModule>().AnyAsync(x => x.ModuleId == grant.ModuleId, ct)) return Conflict();
        if (input.FloorCount is < 1 or > 1000) return BadRequest();
        var floors = input.FloorCount is int count ? Enumerable.Range(1, count).Select(n => n.ToString()).ToArray() : input.Floors?.Select(x => x?.Trim() ?? "").ToArray() ?? [];
        if (floors.Length == 0 || floors.Any(x => x.Length is 0 or > 100) ||
            floors.Distinct(StringComparer.OrdinalIgnoreCase).Count() != floors.Length ||
            string.IsNullOrWhiteSpace(input.ModuleName)) return BadRequest();
        var code = grant.LeaderModuleCode ?? input.ModuleCode?.Trim().ToUpperInvariant() ?? Guid.NewGuid().ToString("N")[..20].ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 30) return BadRequest();
        var moduleId = grant.ModuleId ?? await NewModuleIdAsync(ct);
        grant.ModuleId = moduleId;
        grant.LeaderModuleCode = code;
        db.Add(new LocationModule { ModuleId = moduleId, Code = code, Name = input.ModuleName.Trim() });
        db.AddRange(floors.Select(name => new LocationFloor { FloorId = Guid.NewGuid(), ModuleId = moduleId, Name = name }));
        var brigade = new Brigade { BrigadeId = Guid.NewGuid(), ModuleId = moduleId, Name = input.BrigadeName?.Trim() ?? $"Brigada {code}", LeaderUserId = Actor.UserId };
        db.Add(brigade);
        grant.BrigadeId = brigade.BrigadeId;
        BrigadeAssignmentHistory.Open(db, brigade, Actor.UserId, [], clock.UtcNow);
        var result = await Save("brigade.structure.initialize", moduleId, ct);
        if (result is NoContentResult) await tx.CommitAsync(ct);
        return result;
    }

    [HttpPut("mine/floors/{count:int}")]
    public async Task<IActionResult> Resize(int count, CancellationToken ct)
    {
        if (count is < 1 or > 1000) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var grant = await MyAuthorization(true).SingleOrDefaultAsync(ct);
        if (grant?.BrigadeId == null || grant.ModuleId == null) return StatusCode(403);
        var floors = await db.Set<LocationFloor>().Where(x => x.ModuleId == grant.ModuleId).ToListAsync(ct);
        var desired = Enumerable.Range(1, count).Select(n => n.ToString()).ToHashSet();
        var removed = floors.Where(x => x.IsActive && !desired.Contains(x.Name)).Select(x => x.FloorId).ToList();
        if (await db.Incidents.AnyAsync(x => removed.Contains(x.FloorId) && x.Status == Contracts.Incidents.IncidentStatuses.Active, ct))
            return Conflict("Hay un incidente activo en un piso que se intenta retirar.");
        foreach (var floor in floors) floor.IsActive = desired.Remove(floor.Name);
        foreach (var name in desired)
            db.Add(new LocationFloor { FloorId = Guid.NewGuid(), ModuleId = grant.ModuleId.Value, Name = name });
        var result = await Save("brigade.floors.update", grant.ModuleId.Value, ct);
        if (result is NoContentResult) await tx.CommitAsync(ct);
        return result;
    }

    private async Task<IActionResult> Save(string action, Guid module, CancellationToken ct)
    {
        try { await audit.RecordAsync(new(Actor.UserId, AuditActorKind.User, action, "LocationModule", module), ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 }) { return Conflict(); }
        return NoContent();
    }
}
