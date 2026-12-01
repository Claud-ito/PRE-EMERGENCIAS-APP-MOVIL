using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Identity;

/// <summary>Integración interna con la confirmación de correo de RF01. Invocar después de verificar
/// el código, dentro de la transacción que guarda la cuenta y su rol autorizado.</summary>
public sealed class ConfirmedBrigadeLeader(AppDbContext db, IServerClock clock)
{
    public async Task RecordAsync(Guid userId, CancellationToken ct)
    {
        var brigade = await (from user in db.Users
            join grant in db.AuthorizedEmails on user.NormalizedEmail equals grant.NormalizedEmail
            join team in db.Set<Brigade>() on grant.ModuleId equals team.ModuleId
            where user.UserId == userId && user.DeletedAtUtc == null && user.Role == UserRole.LiderBrigada &&
                user.EmailVerifiedAtUtc != null && ("," + grant.Roles + ",").Contains(",LiderBrigada,")
            select team).Include(x => x.Members).SingleOrDefaultAsync(ct);
        if (brigade is null || await db.Set<BrigadeModuleAssignment>().AnyAsync(x => x.BrigadeId == brigade.BrigadeId &&
            x.EndedAtUtc == null && x.LeaderUserId == userId, ct)) return;
        var now = clock.UtcNow;
        await BrigadeAssignmentHistory.CloseAsync(db, brigade.ModuleId, now, ct);
        BrigadeAssignmentHistory.Open(db, brigade, userId, brigade.Members.Select(m => new BrigadeMemberInput(m.UserId, m.Specialty)), now);
        await db.SaveChangesAsync(ct);
    }
}
