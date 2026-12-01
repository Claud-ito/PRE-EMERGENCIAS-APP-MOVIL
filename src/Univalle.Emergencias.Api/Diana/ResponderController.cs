using System.ComponentModel.DataAnnotations;
using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Diana;

public sealed record ResponderChoice(Guid? ModuleId, [param: Required] string Specialty);

[ApiController, RequirePermission, Route("api/v1/structure")]
public sealed class ResponderController(AppDbContext db, IBrigadeLeaderLookup leaders, IServerClock clock,
    IConfiguration config) : ControllerBase
{
    private AuthenticatedUser Actor => (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
    private string[] Specialties => config.GetSection("Diana:BrigadeSpecialties").Get<string[]>() ?? [];

    [HttpGet("responder/options")]
    public async Task<IActionResult> Options(CancellationToken ct)
    {
        if (Actor.Role != UserRole.Brigadista) return StatusCode(403);
        var modules = await (from team in db.Set<Brigade>() join module in db.Set<LocationModule>() on team.ModuleId equals module.ModuleId
            where team.IsActive && module.IsActive orderby module.Name select new { module.ModuleId, module.Name }).ToListAsync(ct);
        return Ok(new { modules, specialties = Specialties });
    }

    [HttpGet("responder/mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (Actor.Role != UserRole.Brigadista) return StatusCode(403);
        var assignment = await (from member in db.Set<BrigadeMembership>() join team in db.Set<Brigade>() on member.BrigadeId equals team.BrigadeId
            join module in db.Set<LocationModule>() on team.ModuleId equals module.ModuleId
            where member.UserId == Actor.UserId select new { module.ModuleId, module.Name, team.BrigadeId, member.Specialty }).SingleOrDefaultAsync(ct);
        var specialty = assignment?.Specialty ?? (await db.ResponderProfiles.FindAsync([Actor.UserId], ct))?.Specialty;
        var leader = assignment == null ? null : await leaders.GetCurrentLeaderAsync(assignment.ModuleId, clock.UtcNow, ct);
        return Ok(new { assignment, specialty, leader });
    }

    [HttpPut("responder/mine")]
    public async Task<IActionResult> Choose(ResponderChoice input, CancellationToken ct)
    {
        if (Actor.Role != UserRole.Brigadista || !await db.Users.AnyAsync(x => x.UserId == Actor.UserId && x.EmailVerifiedAtUtc != null, ct))
            return StatusCode(403);
        if (!Specialties.Contains(input.Specialty)) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var profile = await db.ResponderProfiles.FindAsync([Actor.UserId], ct);
        var existing = await db.Set<BrigadeMembership>().SingleOrDefaultAsync(x => x.UserId == Actor.UserId, ct);
        if (existing != null)
        {
            var assigned = await db.Set<Brigade>().SingleAsync(x => x.BrigadeId == existing.BrigadeId, ct);
            return assigned.ModuleId == input.ModuleId && existing.Specialty == input.Specialty ? NoContent() : Conflict();
        }
        if (profile != null) return input.ModuleId == null && profile.Specialty == input.Specialty ? NoContent() : Conflict();
        db.ResponderProfiles.Add(new() { UserId = Actor.UserId, Specialty = input.Specialty });
        if (input.ModuleId.HasValue)
        {
            var team = await db.Set<Brigade>().Include(x => x.Members).SingleOrDefaultAsync(x => x.ModuleId == input.ModuleId && x.IsActive, ct);
            if (team == null) return BadRequest();
            team.Members.Add(new() { UserId = Actor.UserId, Specialty = input.Specialty });
            await UpdateHistory(team, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    private async Task<Brigade?> MyTeam(CancellationToken ct)
    {
        if (Actor.Role != UserRole.LiderBrigada) return null;
        return await (from team in db.Set<Brigade>().Include(x => x.Members)
            join grant in db.AuthorizedEmails on team.ModuleId equals grant.ModuleId
            join user in db.Users on grant.NormalizedEmail equals user.NormalizedEmail
            where user.UserId == Actor.UserId && user.EmailVerifiedAtUtc != null && user.DeletedAtUtc == null &&
                ("," + grant.Roles + ",").Contains(",LiderBrigada,") select team).SingleOrDefaultAsync(ct);
    }

    [HttpGet("mine/available")]
    public async Task<IActionResult> Available(string? search, CancellationToken ct)
    {
        if (await MyTeam(ct) == null) return StatusCode(403);
        var term = search?.Trim() ?? "";
        return Ok(await (from profile in db.ResponderProfiles join user in db.Users on profile.UserId equals user.UserId
            where user.Role == UserRole.Brigadista && user.DeletedAtUtc == null &&
                !db.Set<BrigadeMembership>().Any(x => x.UserId == user.UserId) &&
                (user.Username.Contains(term) || user.Email.Contains(term))
            orderby user.Username select new { user.UserId, user.Username, user.Email, profile.Specialty }).ToListAsync(ct));
    }

    [HttpPut("mine/members/{userId:guid}")]
    public Task<IActionResult> Add(Guid userId, CancellationToken ct) => Change(userId, true, ct);

    [HttpDelete("mine/members/{userId:guid}")]
    public Task<IActionResult> Remove(Guid userId, CancellationToken ct) => Change(userId, false, ct);

    private async Task<IActionResult> Change(Guid userId, bool add, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var team = await MyTeam(ct);
        if (team == null) return StatusCode(403);
        var member = await db.Set<BrigadeMembership>().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (member != null && member.BrigadeId != team.BrigadeId) return Conflict();
        var profile = await db.ResponderProfiles.FindAsync([userId], ct);
        if (add)
        {
            if (!await db.Users.AnyAsync(x => x.UserId == userId && x.Role == UserRole.Brigadista && x.DeletedAtUtc == null, ct)) return NotFound();
            if (member != null) return NoContent();
            if (profile == null) return Conflict("El brigadista debe elegir su especialidad.");
            team.Members.Add(new() { UserId = userId, Specialty = profile.Specialty });
        }
        else
        {
            if (member == null) return NoContent();
            if (profile == null) db.ResponderProfiles.Add(new() { UserId = userId, Specialty = member.Specialty });
            team.Members.Remove(member);
            db.Remove(member);
        }
        await UpdateHistory(team, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    private async Task UpdateHistory(Brigade team, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var leader = await leaders.GetCurrentLeaderAsync(team.ModuleId, now, ct);
        await BrigadeAssignmentHistory.CloseAsync(db, team.ModuleId, now, ct);
        if (leader != null) BrigadeAssignmentHistory.Open(db, team, leader.UserId,
            team.Members.Select(x => new BrigadeMemberInput(x.UserId, x.Specialty)), now);
    }
}
