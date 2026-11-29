using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Identity;

public sealed class BrigadeUserDirectory(AppDbContext db) : IBrigadeUserDirectory
{
    public async Task<IReadOnlyList<BrigadeUser>> GetAssignableUsersAsync(
        CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            // Activa/Inactiva es un estado personal (RF03 V5); solo se excluyen cuentas eliminadas.
            .Where(x => x.DeletedAtUtc == null && (x.Role == UserRole.LiderBrigada || x.Role == UserRole.Brigadista))
            .OrderBy(x => x.Username)
            .Select(x => new BrigadeUser(x.UserId, x.Username, x.Role, true))
            .ToListAsync(cancellationToken);
}
