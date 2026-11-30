using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Diana;

[ApiController, Route("api/v1/brigades"), DianaAccess(PermissionCodes.ManageBrigades)]
public sealed class BrigadesController(AppDbContext db, IAuditTrail audit, IServerClock clock,
    IConfiguration configuration) : DianaControllerBase(db, audit)
{
    private string[] Specialties => configuration.GetSection("Diana:BrigadeSpecialties").Get<string[]>() ?? [];
    [HttpGet("specialties")]
    public IActionResult GetSpecialties() => SpecialtiesValid() ? Ok(Specialties) :
        Error(503, "specialties_pending_confirmation", "Falta confirmar las tres especialidades del Sprint 0.");
    private bool SpecialtiesValid() => Specialties.Length == 3 && Specialties.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 100)
        && Specialties.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3;
    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken ct) {
        var users = HttpContext.RequestServices.GetService<IBrigadeUserDirectory>();
        return users is null ? Error(503, "users_not_integrated", "La consulta de cuentas todavía no está disponible.") :
            Ok((await users.GetAssignableUsersAsync(ct)).Where(x => x.IsActive && x.Role is UserRole.LiderBrigada or UserRole.Brigadista));
    }
    [HttpGet("modules/{moduleId:guid}/leader")]
    public async Task<IActionResult> ModuleLeader(Guid moduleId, CancellationToken ct) {
        if (!await Db.Set<LocationModule>().AnyAsync(x => x.ModuleId == moduleId, ct)) return NotFound();
        var directory = HttpContext.RequestServices.GetService<IBrigadeUserDirectory>();
        if (directory is null) return Error(503, "users_not_integrated", "La consulta de cuentas todavía no está disponible.");
        var lookup = HttpContext.RequestServices.GetRequiredService<IBrigadeLeaderLookup>();
        var leader = await lookup.GetCurrentLeaderAsync(moduleId, clock.UtcNow, ct);
        if (leader is null) return Ok(new ModuleBrigadeStatus(moduleId, null));
        var brigade = await Db.Set<Brigade>().AsNoTracking().SingleAsync(x => x.BrigadeId == leader.BrigadeId, ct);
        var users = await directory.GetAssignableUsersAsync(ct);
        var leaderName = users.FirstOrDefault(x => x.UserId == leader.UserId)?.DisplayName ?? leader.UserId.ToString();
        var members = leader.Members.Select(m => new BrigadeMemberView(m.UserId,
            users.FirstOrDefault(u => u.UserId == m.UserId)?.DisplayName ?? m.UserId.ToString(), m.Specialty)).ToArray();
        return Ok(new ModuleBrigadeStatus(moduleId, new BrigadeLeaderView(brigade.BrigadeId, brigade.Name,
            leader.UserId, leaderName, members)));
    }
    [HttpGet]
    public async Task<IActionResult> List(bool includeInactive = false, CancellationToken ct = default) {
        var brigades = await Db.Set<Brigade>().AsNoTracking().Include(x => x.Members).Where(x => includeInactive || x.IsActive).OrderBy(x => x.Name).ToListAsync(ct);
        var result = new List<BrigadeView>();
        var lookup = HttpContext.RequestServices.GetRequiredService<IBrigadeLeaderLookup>();
        foreach (var brigade in brigades)
        {
            var leader = await lookup.GetCurrentLeaderAsync(brigade.ModuleId, clock.UtcNow, ct);
            result.Add(new(brigade.BrigadeId, brigade.Name, leader?.UserId, brigade.IsActive,
                brigade.Members.Select(m => new BrigadeMemberInput(m.UserId, m.Specialty)).ToArray(), brigade.ModuleId));
        }
        return Ok(result);
    }
    [HttpPut("{id:guid}/members")]
    public async Task<IActionResult> Members(Guid id, BrigadeMemberInput[] members, CancellationToken ct)
    {
        if (!SpecialtiesValid()) return GetSpecialties();
        await using var tx = await Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var brigade = await Db.Set<Brigade>().Include(x => x.Members).SingleOrDefaultAsync(x => x.BrigadeId == id, ct);
        if (brigade is null) return NotFound();
        if (members.Any(m => m is null || m.UserId == Guid.Empty)) return BadRequest();
        var ids = members.Select(m => m.UserId).ToArray();
        if (ids.Distinct().Count() != ids.Length || members.Any(m => !Specialties.Contains(m.Specialty)))
            return BadRequest();
        var users = await Db.Users.Where(x => ids.Contains(x.UserId) && x.DeletedAtUtc == null &&
            (x.Role == UserRole.Brigadista || x.Role == UserRole.LiderBrigada)).CountAsync(ct);
        if (users != ids.Length) return BadRequest();
        var now = clock.UtcNow;
        var leader = await HttpContext.RequestServices.GetRequiredService<IBrigadeLeaderLookup>().GetCurrentLeaderAsync(brigade.ModuleId, now, ct);
        await BrigadeAssignmentHistory.CloseAsync(Db, brigade.ModuleId, now, ct);
        if (leader is not null) BrigadeAssignmentHistory.Open(Db, brigade, leader.UserId, members, now);
        foreach (var previous in brigade.Members.ToArray())
        {
            var updated = members.SingleOrDefault(m => m.UserId == previous.UserId);
            if (updated is null) Db.Remove(previous);
            else previous.Specialty = updated.Specialty;
        }
        foreach (var member in members.Where(m => brigade.Members.All(x => x.UserId != m.UserId)))
            brigade.Members.Add(new() { UserId = member.UserId, Specialty = member.Specialty });
        var result = await SaveAsync("brigade.members.update", "Brigade", id, ct);
        if (result is NoContentResult) await tx.CommitAsync(ct);
        return result;
    }
}
