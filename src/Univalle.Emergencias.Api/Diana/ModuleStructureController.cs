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
    [param: Required, MaxLength(150)] string BrigadeName, string[] Floors);

[ApiController, Route("api/v1/structure"), RequirePermission]
public sealed class ModuleStructureController(AppDbContext db, IAuditTrail audit, IConfiguration config, Contracts.Common.IServerClock clock) : ControllerBase
{
    private AuthenticatedUser Actor => (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
    private IQueryable<LeaderAuthorization> Authorizations(bool forUpdate) =>
        forUpdate && db.Database.IsSqlServer()
            ? db.Set<LeaderAuthorization>().FromSqlRaw("SELECT * FROM ModuleLeaderAuthorizations WITH (UPDLOCK)")
            : db.Set<LeaderAuthorization>();
    private IQueryable<LeaderAuthorization> MyAuthorization(bool forUpdate = false) =>
        from grant in Authorizations(forUpdate)
        join user in db.Users on grant.NormalizedEmail equals user.NormalizedEmail
        where user.UserId == Actor.UserId && user.IsActive && user.Role == UserRole.LiderBrigada &&
            user.ConfirmedNormalizedEmail == grant.NormalizedEmail
        select grant;

    [HttpPut("authorizations/{code}"), DianaAccess(PermissionCodes.ManageBrigades)]
    public async Task<IActionResult> Authorize(string code, LeaderEmail input, CancellationToken ct)
    {
        code = code.Trim().ToUpperInvariant();
        var email = input.Email.Trim().ToUpperInvariant();
        if (code.Length is 0 or > 30 || !new EmailAddressAttribute().IsValid(email)) return BadRequest();
        var domains = config.GetSection("Identity:InstitutionalEmailDomains").Get<string[]>() ?? [];
        if (domains.Length == 0) return Problem("Configura los dominios institucionales autorizados.", statusCode: 503);
        if (!domains.Contains(email.Split('@').Last(), StringComparer.OrdinalIgnoreCase)) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var grant = await Authorizations(true).SingleOrDefaultAsync(x => x.ModuleCode == code, ct);
        if (grant is null)
        {
            var existing = await db.Set<LocationModule>().SingleOrDefaultAsync(x => x.Code == code, ct);
            db.Add(grant = new LeaderAuthorization { ModuleId = existing?.ModuleId ?? Guid.NewGuid(), ModuleCode = code });
        }
        if (grant.NormalizedEmail != email)
        {
            var now = clock.UtcNow;
            await BrigadeAssignmentHistory.CloseAsync(db, grant.ModuleId, now, ct);
            grant.NormalizedEmail = email;
            var brigade = await db.Set<Brigade>().Include(x => x.Members).SingleOrDefaultAsync(x => x.ModuleId == grant.ModuleId, ct);
            var verified = await db.Users.SingleOrDefaultAsync(x => x.NormalizedEmail == email && x.ConfirmedNormalizedEmail == email &&
                x.Role == UserRole.LiderBrigada && x.IsActive, ct);
            if (brigade is not null && verified is not null)
                BrigadeAssignmentHistory.Open(db, brigade, verified.UserId,
                    brigade.Members.Select(m => new Contracts.Diana.BrigadeMemberInput(m.UserId, m.Specialty)), now);
        }
        var result = await Save("brigade.leader.authorize", grant.ModuleId, ct);
        if (result is NoContentResult) await tx.CommitAsync(ct);
        return result;
    }

    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var grant = await MyAuthorization().SingleOrDefaultAsync(ct);
        if (grant is null) return StatusCode(403);
        var module = await db.Set<LocationModule>().FindAsync([grant.ModuleId], ct);
        var brigade = await db.Set<Brigade>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.ModuleId == grant.ModuleId, ct);
        var floors = await db.Set<LocationFloor>().Where(x => x.ModuleId == grant.ModuleId).OrderBy(x => x.Name).ToListAsync(ct);
        var tasks = await (from result in db.Set<Coordination.SpecialtyResult>()
            join incident in db.Incidents on result.IncidentId equals incident.IncidentId
            where result.ModuleId == grant.ModuleId && incident.Status == Contracts.Incidents.IncidentStatuses.Active
            select result).ToListAsync(ct);
        var members = await (from member in db.Set<BrigadeMembership>()
            join team in db.Set<Brigade>() on member.BrigadeId equals team.BrigadeId
            join user in db.Users on member.UserId equals user.UserId into accounts
            from user in accounts.DefaultIfEmpty()
            where team.ModuleId == grant.ModuleId
            select new { member.UserId, DisplayName = user == null ? "Cuenta eliminada" : user.Username, member.Specialty }).ToListAsync(ct);
        return Ok(new { tasks, members, grant.ModuleId, grant.ModuleCode, module, floors,
            brigade = brigade is null ? null : new { brigade.BrigadeId, brigade.Name, leaderUserId = Actor.UserId } });
    }

    [HttpPost("mine")]
    public async Task<IActionResult> Initialize(StructureInput input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var grant = await MyAuthorization(true).SingleOrDefaultAsync(ct);
        if (grant is null) return StatusCode(403);
        if (await db.Set<LocationModule>().AnyAsync(x => x.ModuleId == grant.ModuleId, ct)) return Conflict();
        var floors = input.Floors?.Select(x => x?.Trim() ?? "").ToArray() ?? [];
        if (floors.Length == 0 || floors.Any(x => x.Length is 0 or > 100) ||
            floors.Distinct(StringComparer.OrdinalIgnoreCase).Count() != floors.Length ||
            string.IsNullOrWhiteSpace(input.ModuleName) || string.IsNullOrWhiteSpace(input.BrigadeName)) return BadRequest();
        db.Add(new LocationModule { ModuleId = grant.ModuleId, Code = grant.ModuleCode, Name = input.ModuleName.Trim() });
        db.AddRange(floors.Select(name => new LocationFloor { FloorId = Guid.NewGuid(), ModuleId = grant.ModuleId, Name = name }));
        var brigade = new Brigade { BrigadeId = Guid.NewGuid(), ModuleId = grant.ModuleId, Name = input.BrigadeName.Trim(), LeaderUserId = Actor.UserId };
        db.Add(brigade);
        BrigadeAssignmentHistory.Open(db, brigade, Actor.UserId, [], clock.UtcNow);
        var result = await Save("brigade.structure.initialize", grant.ModuleId, ct);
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
