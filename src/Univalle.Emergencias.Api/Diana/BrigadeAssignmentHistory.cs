using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Contracts.Diana;

namespace Univalle.Emergencias.Api.Diana;

internal static class BrigadeAssignmentHistory
{
    // The caller owns the transaction. Close the old row before reusing the filtered unique key.
    public static async Task CloseAsync(AppDbContext db, Guid moduleId, DateTimeOffset instant, CancellationToken ct)
    {
        var open = await db.Set<BrigadeModuleAssignment>().SingleOrDefaultAsync(x =>
            x.ModuleId == moduleId && x.EndedAtUtc == null, ct);
        if (open is null) return;
        open.EndedAtUtc = instant;
        await db.SaveChangesAsync(ct);
    }

    public static void Open(AppDbContext db, Brigade brigade, Guid leader, IEnumerable<BrigadeMemberInput> members,
        DateTimeOffset instant)
    {
        brigade.LeaderUserId = leader;
        db.Add(new BrigadeModuleAssignment {
            AssignmentId = Guid.NewGuid(), ModuleId = brigade.ModuleId, BrigadeId = brigade.BrigadeId,
            LeaderUserId = leader, MembersJson = JsonSerializer.Serialize(members), StartedAtUtc = instant
        });
    }
}
