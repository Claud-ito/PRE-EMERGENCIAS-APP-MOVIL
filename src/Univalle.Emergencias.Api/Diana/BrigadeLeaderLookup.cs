using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Contracts.Brigades;
using Univalle.Emergencias.Contracts.Diana;

namespace Univalle.Emergencias.Api.Diana;

public sealed class BrigadeLeaderLookup(AppDbContext db) : IBrigadeLeaderLookup
{
    public async Task<ModuleLeader?> GetCurrentLeaderAsync(Guid moduleId, DateTimeOffset instantUtc, CancellationToken ct = default)
    {
        var closed = db.Set<BrigadeModuleAssignment>().AsNoTracking()
            .Where(x => x.ModuleId == moduleId && x.EndedAtUtc != null);
        // SQLite tests store datetimeoffset as text and cannot compare it on the server.
        var past = db.Database.IsSqlServer()
            ? await closed.SingleOrDefaultAsync(x => x.StartedAtUtc <= instantUtc && instantUtc < x.EndedAtUtc, ct)
            : (await closed.ToListAsync(ct)).SingleOrDefault(x => x.StartedAtUtc <= instantUtc && instantUtc < x.EndedAtUtc);
        if (past is not null)
        {
            var roster = JsonSerializer.Deserialize<BrigadeMemberInput[]>(past.MembersJson) ?? [];
            return new(past.LeaderUserId, past.BrigadeId, moduleId,
                roster.Select(x => new BrigadeMember(x.UserId, x.Specialty)).ToArray());
        }
        var leader = await (from brigade in db.Set<Brigade>()
            join grant in db.AuthorizedEmails on brigade.ModuleId equals grant.ModuleId
            join user in db.Users on grant.NormalizedEmail equals user.NormalizedEmail
            where brigade.ModuleId == moduleId && brigade.IsActive && user.DeletedAtUtc == null &&
                user.Role == Contracts.Identity.UserRole.LiderBrigada && user.EmailVerifiedAtUtc != null && ("," + grant.Roles + ",").Contains(",LiderBrigada,")
            select new { brigade.BrigadeId, user.UserId }).SingleOrDefaultAsync(ct);
        if (leader is null) return null;
        var members = await (from member in db.Set<BrigadeMembership>()
            join user in db.Users on member.UserId equals user.UserId
            where member.BrigadeId == leader.BrigadeId && user.DeletedAtUtc == null &&
                (user.Role == Contracts.Identity.UserRole.LiderBrigada || user.Role == Contracts.Identity.UserRole.Brigadista)
            select new BrigadeMember(member.UserId, member.Specialty)).ToArrayAsync(ct);
        return new(leader.UserId, leader.BrigadeId, moduleId, members);
    }
}
