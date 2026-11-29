using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Identity;

[ApiController]
[Route(AuthRoutes.Base)]
public sealed class AuthController(
    AppDbContext db,
    SessionService sessions,
    AccountRegistrationService registration,
    IServerClock clock,
    IAuditTrail audit) : ControllerBase
{
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await sessions.LoginAsync(request, cancellationToken);
        return result is null
            ? ProblemResult(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthenticated,
                "Correo o contraseña incorrectos.")
            : Ok(result);
    }

    /// <summary>Inicia el registro y envía el código de verificación al correo.</summary>
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterAccountRequest request, CancellationToken cancellationToken) =>
        ToResult(await registration.StartAsync(request, cancellationToken));

    /// <summary>Confirma el código de un solo uso, crea la cuenta y abre la sesión.</summary>
    [HttpPost("register/verify")]
    public async Task<IActionResult> Verify(VerifyRegistrationRequest request, CancellationToken cancellationToken) =>
        ToResult(await registration.VerifyAsync(request, cancellationToken));

    [HttpPost("register/resend")]
    public async Task<IActionResult> Resend(ResendRegistrationCodeRequest request, CancellationToken cancellationToken) =>
        ToResult(await registration.ResendAsync(request, cancellationToken));

    [HttpGet("me")]
    [RequirePermission]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
        var user = await db.Users.AsNoTracking().SingleAsync(
            x => x.UserId == actor.UserId, cancellationToken);
        return Ok(new CurrentSessionResponse(RolePermissions.ToSessionUser(user), clock.UtcNow));
    }

    /// <summary>RF03: el titular marca su cuenta Activa o Inactiva; ninguna de las dos bloquea el ingreso.</summary>
    [HttpPut("me/status")]
    [RequirePermission]
    public async Task<IActionResult> UpdateMyStatus(UpdateMyStatusRequest request, CancellationToken cancellationToken)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
        var user = await db.Users.SingleAsync(x => x.UserId == actor.UserId, cancellationToken);
        if (user.IsActive != request.IsActive)
        {
            var now = clock.UtcNow.ToUniversalTime();
            user.IsActive = request.IsActive;
            user.DeactivatedAtUtc = request.IsActive ? null : now;
            user.UpdatedAtUtc = now;
            await audit.RecordAsync(new AuditWriteRequest(
                user.UserId, AuditActorKind.User,
                request.IsActive ? "user.mark-active" : "user.mark-inactive",
                "UserAccount", user.UserId), cancellationToken);
        }
        return Ok(new CurrentSessionResponse(RolePermissions.ToSessionUser(user), clock.UtcNow));
    }

    [HttpPost("logout")]
    [RequirePermission]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
        var token = BearerToken.FromRequest(Request)!;
        await sessions.RevokeAsync(token, actor.UserId, cancellationToken);
        return NoContent();
    }

    private IActionResult ToResult(RegistrationResult result) => result switch
    {
        RegistrationResult.Pending pending => Accepted(pending.Value),
        RegistrationResult.Completed completed => Ok(completed.Value),
        RegistrationResult.Failed failed => ProblemResult(failed.Status, failed.Code, failed.Title),
        _ => throw new InvalidOperationException()
    };

    internal static ObjectResult ProblemResult(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}

/// <summary>
/// RF03: SySO/Mantenimiento consultan cuentas con filtros de estado y rol, buscan por correo y
/// eliminan solo las cuentas que su titular marcó Inactivas. Las cuentas las crea cada persona.
/// </summary>
[ApiController]
[Route(UserRoutes.Base)]
[RequirePermission(PermissionCodes.ManageUsers)]
public sealed class UsersController(
    AppDbContext db,
    IServerClock clock,
    IAuditTrail audit) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        UserStatusFilter status = UserStatusFilter.All,
        UserRole? role = null,
        string? email = null,
        CancellationToken cancellationToken = default)
    {
        var query = db.Users.AsNoTracking().Where(x => x.DeletedAtUtc == null);
        if (status == UserStatusFilter.Active) query = query.Where(x => x.IsActive);
        if (status == UserStatusFilter.Inactive) query = query.Where(x => !x.IsActive);
        if (role is not null) query = query.Where(x => x.Role == role);
        var search = email?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            var normalized = search.ToUpperInvariant();
            query = query.Where(x => x.NormalizedEmail.Contains(normalized));
        }
        var users = await query
            .OrderBy(x => x.NormalizedEmail)
            .Select(x => new UserView(
                x.UserId, x.Username, x.Email, x.Role,
                x.IsActive, x.CreatedAtUtc, x.DeactivatedAtUtc))
            .ToListAsync(cancellationToken);
        return Ok(users);
    }

    [HttpGet("{userId:guid}")]
    public async Task<IActionResult> Get(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(
            x => x.UserId == userId && x.DeletedAtUtc == null, cancellationToken);
        return user is null ? NotFound() : Ok(ToView(user));
    }

    /// <summary>
    /// Eliminación definitiva de una cuenta Inactiva: revoca sesiones y autorización administrativa y
    /// conserva solo la referencia histórica mínima para incidentes, fichas e informes.
    /// </summary>
    [HttpDelete("{userId:guid}")]
    public async Task<IActionResult> Delete(Guid userId, CancellationToken cancellationToken)
    {
        var actor = (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;
        if (actor.UserId == userId)
            return Conflict("No puedes eliminar tu propia cuenta.");
        var user = await db.Users.Include(x => x.Sessions).SingleOrDefaultAsync(
            x => x.UserId == userId && x.DeletedAtUtc == null, cancellationToken);
        if (user is null) return NotFound();
        if (user.IsActive)
            return AuthController.ProblemResult(409, AccountErrorCodes.AccountNotInactive,
                "Solo se pueden eliminar cuentas que su titular marcó como Inactivas.");

        var now = clock.UtcNow.ToUniversalTime();
        var authorization = await db.AuthorizedEmails.SingleOrDefaultAsync(
            x => x.NormalizedEmail == user.NormalizedEmail, cancellationToken);
        if (authorization is not null)
        {
            // El vínculo con módulo/brigada se conserva para asignar el correo del sustituto.
            if (authorization.ModuleId is null && authorization.BrigadeId is null)
                db.AuthorizedEmails.Remove(authorization);
            else
            {
                authorization.SetRoles([]);
                authorization.UpdatedAtUtc = now;
                authorization.UpdatedByUserId = actor.UserId;
            }
        }
        AccountDeletion.Apply(user, now);
        await audit.RecordAsync(new AuditWriteRequest(
            actor.UserId, AuditActorKind.User, "user.delete", "UserAccount", userId),
            cancellationToken);
        return NoContent();
    }

    private static UserView ToView(UserAccount user) =>
        new(user.UserId, user.Username, user.Email, user.Role,
            user.IsActive, user.CreatedAtUtc, user.DeactivatedAtUtc);

    private static ObjectResult Conflict(string title) =>
        AuthController.ProblemResult(409, AccountErrorCodes.Conflict, title);
}

public static class AccountDeletion
{
    /// <summary>
    /// Conserva el identificador y el nombre de usuario como referencia histórica. Libera el correo y
    /// el nombre normalizado para que puedan registrarse de nuevo y deja la contraseña inutilizable.
    /// </summary>
    public static void Apply(UserAccount user, DateTimeOffset now)
    {
        var tombstone = user.UserId.ToString("N");
        user.NormalizedUsername = "#DELETED#" + tombstone;
        user.Email = $"deleted-{tombstone}@deleted.invalid";
        user.NormalizedEmail = user.Email.ToUpperInvariant();
        user.FullName = user.Username;
        user.DeletedAtUtc = now;
        user.UpdatedAtUtc = now;
        PasswordCredentials.Invalidate(user);
        foreach (var session in user.Sessions.Where(x => x.RevokedAtUtc is null))
            session.RevokedAtUtc = now;
    }
}

/// <summary>
/// RF02: lista de correos institucionales autorizados para registrar cuentas administrativas, con
/// sus roles y el vínculo con módulo/brigada. La mantienen SySO y Mantenimiento.
/// </summary>
[ApiController]
[Route(AuthorizedEmailRoutes.Base)]
[RequirePermission(PermissionCodes.ManageUsers)]
public sealed class AuthorizedEmailsController(
    AppDbContext db,
    IServerClock clock,
    IAuditTrail audit,
    Microsoft.Extensions.Options.IOptions<RegistrationSettings> settings) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(string? email = null, CancellationToken cancellationToken = default)
    {
        var query = db.AuthorizedEmails.AsNoTracking();
        var search = email?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            var normalized = search.ToUpperInvariant();
            query = query.Where(x => x.NormalizedEmail.Contains(normalized));
        }
        var rows = await query.OrderBy(x => x.NormalizedEmail).ToListAsync(cancellationToken);
        return Ok(await ToViewsAsync(rows, cancellationToken));
    }

    [HttpGet("{authorizedEmailId:guid}")]
    public async Task<IActionResult> Get(Guid authorizedEmailId, CancellationToken cancellationToken)
    {
        var row = await db.AuthorizedEmails.AsNoTracking().SingleOrDefaultAsync(
            x => x.AuthorizedEmailId == authorizedEmailId, cancellationToken);
        return row is null ? NotFound() : Ok((await ToViewsAsync([row], cancellationToken))[0]);
    }

    [HttpPost]
    public async Task<IActionResult> Create(AuthorizedEmailInput input, CancellationToken cancellationToken)
    {
        var error = await ValidateAsync(input, cancellationToken);
        if (error is not null) return error;
        var email = input.Email!.Trim();
        var normalized = AccountValidation.Normalize(email);
        if (await db.AuthorizedEmails.AnyAsync(x => x.NormalizedEmail == normalized, cancellationToken))
            return Conflict("Ese correo ya está autorizado. Edita su registro.");

        var now = clock.UtcNow.ToUniversalTime();
        var actor = Actor;
        var row = new AuthorizedEmail
        {
            AuthorizedEmailId = Guid.CreateVersion7(now),
            Email = email,
            NormalizedEmail = normalized,
            ModuleId = input.ModuleId,
            BrigadeId = input.BrigadeId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = actor.UserId,
            UpdatedByUserId = actor.UserId
        };
        row.SetRoles(input.Roles!);
        db.AuthorizedEmails.Add(row);
        try
        {
            await RecordAsync("authorized-email.create", row, cancellationToken);
        }
        catch (DbUpdateException ex) when (AccountValidation.IsDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return Conflict("Ese correo ya está autorizado. Edita su registro.");
        }
        return CreatedAtAction(nameof(Get), new { authorizedEmailId = row.AuthorizedEmailId },
            (await ToViewsAsync([row], cancellationToken))[0]);
    }

    /// <summary>
    /// Cambia correo, roles o vínculo. Sustituir al líder: se cambia el correo y se conserva el mismo
    /// vínculo de brigada. Si la cuenta anterior pierde su rol autorizado, vuelve a Comunidad.
    /// </summary>
    [HttpPut("{authorizedEmailId:guid}")]
    public async Task<IActionResult> Update(
        Guid authorizedEmailId, AuthorizedEmailInput input, CancellationToken cancellationToken)
    {
        var error = await ValidateAsync(input, cancellationToken);
        if (error is not null) return error;
        var row = await db.AuthorizedEmails.SingleOrDefaultAsync(
            x => x.AuthorizedEmailId == authorizedEmailId, cancellationToken);
        if (row is null) return NotFound();
        var email = input.Email!.Trim();
        var normalized = AccountValidation.Normalize(email);
        if (await db.AuthorizedEmails.AnyAsync(x => x.NormalizedEmail == normalized
                && x.AuthorizedEmailId != authorizedEmailId, cancellationToken))
            return Conflict("Ese correo ya está autorizado en otro registro.");

        var roles = input.Roles!.ToHashSet();
        var actor = Actor;
        var previous = await db.Users.Include(x => x.Sessions).SingleOrDefaultAsync(
            x => x.NormalizedEmail == row.NormalizedEmail && x.DeletedAtUtc == null, cancellationToken);
        var loses = previous is not null && previous.Role != UserRole.ComunidadTestigo
            && (row.NormalizedEmail != normalized || !roles.Contains(previous.Role));
        if (loses && previous!.UserId == actor.UserId)
            return Conflict("No puedes retirar tu propia autorización administrativa.");

        var now = clock.UtcNow.ToUniversalTime();
        if (loses) RevokeAdministrativeRole(previous!, now);
        row.Email = email;
        row.NormalizedEmail = normalized;
        row.SetRoles(roles);
        row.ModuleId = input.ModuleId;
        row.BrigadeId = input.BrigadeId;
        row.UpdatedAtUtc = now;
        row.UpdatedByUserId = actor.UserId;
        try
        {
            await RecordAsync("authorized-email.update", row, cancellationToken,
                loses ? previous!.UserId : null);
        }
        catch (DbUpdateException ex) when (AccountValidation.IsDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return Conflict("Ese correo ya está autorizado en otro registro.");
        }
        return Ok((await ToViewsAsync([row], cancellationToken))[0]);
    }

    /// <summary>Retira la autorización. La cuenta registrada con ese correo pierde su rol administrativo.</summary>
    [HttpDelete("{authorizedEmailId:guid}")]
    public async Task<IActionResult> Delete(Guid authorizedEmailId, CancellationToken cancellationToken)
    {
        var row = await db.AuthorizedEmails.SingleOrDefaultAsync(
            x => x.AuthorizedEmailId == authorizedEmailId, cancellationToken);
        if (row is null) return NotFound();
        var actor = Actor;
        var registered = await db.Users.Include(x => x.Sessions).SingleOrDefaultAsync(
            x => x.NormalizedEmail == row.NormalizedEmail && x.DeletedAtUtc == null, cancellationToken);
        if (registered?.UserId == actor.UserId)
            return Conflict("No puedes retirar tu propia autorización administrativa.");
        var now = clock.UtcNow.ToUniversalTime();
        var revoked = registered is not null && registered.Role != UserRole.ComunidadTestigo;
        if (revoked) RevokeAdministrativeRole(registered!, now);
        db.AuthorizedEmails.Remove(row);
        await RecordAsync("authorized-email.delete", row, cancellationToken, revoked ? registered!.UserId : null);
        return NoContent();
    }

    private AuthenticatedUser Actor => (AuthenticatedUser)HttpContext.Items[RequirePermissionAttribute.ActorKey]!;

    private static void RevokeAdministrativeRole(UserAccount user, DateTimeOffset now)
    {
        user.Role = UserRole.ComunidadTestigo;
        user.UpdatedAtUtc = now;
        foreach (var session in user.Sessions.Where(x => x.RevokedAtUtc is null))
            session.RevokedAtUtc = now;
    }

    private async Task<ObjectResult?> ValidateAsync(AuthorizedEmailInput input, CancellationToken cancellationToken)
    {
        var error = AccountValidation.Email(input.Email);
        if (error is not null) return Bad(error);
        if (!settings.Value.IsInstitutional(input.Email!))
            return Bad("Usa un correo institucional para una cuenta administrativa.");
        if (input.Roles is null || input.Roles.Count == 0)
            return Bad("Autoriza al menos un rol administrativo.");
        if (input.Roles.Any(x => !AuthorizedRoles.Administrative.Contains(x)))
            return Bad("Solo se autorizan los roles SySO, Mantenimiento, LiderBrigada, Brigadista y Medico.");
        if (input.ModuleId is { } moduleId
            && !await db.Set<LocationModule>().AnyAsync(x => x.ModuleId == moduleId, cancellationToken))
            return Bad("El módulo indicado no existe.");
        if (input.BrigadeId is { } brigadeId
            && !await db.Set<Brigade>().AnyAsync(x => x.BrigadeId == brigadeId, cancellationToken))
            return Bad("La brigada indicada no existe.");
        return null;
    }

    private async Task<List<AuthorizedEmailView>> ToViewsAsync(
        IReadOnlyCollection<AuthorizedEmail> rows, CancellationToken cancellationToken)
    {
        var emails = rows.Select(x => x.NormalizedEmail).ToList();
        var users = await db.Users.AsNoTracking()
            .Where(x => x.DeletedAtUtc == null && emails.Contains(x.NormalizedEmail))
            .Select(x => new { x.UserId, x.Username, x.Role, x.NormalizedEmail })
            .ToDictionaryAsync(x => x.NormalizedEmail, cancellationToken);
        return rows.Select(x =>
        {
            var user = users.GetValueOrDefault(x.NormalizedEmail);
            return new AuthorizedEmailView(
                x.AuthorizedEmailId, x.Email, x.GetRoles(), x.ModuleId, x.BrigadeId,
                user?.UserId, user?.Username, user?.Role, x.CreatedAtUtc, x.UpdatedAtUtc);
        }).ToList();
    }

    private async Task RecordAsync(
        string action, AuthorizedEmail row, CancellationToken cancellationToken, Guid? revokedUserId = null)
    {
        var metadata = $"{{\"roles\":\"{row.Roles}\",\"moduleId\":{Json(row.ModuleId)},\"brigadeId\":{Json(row.BrigadeId)}," +
            $"\"revokedUserId\":{Json(revokedUserId)}}}";
        await audit.RecordAsync(new AuditWriteRequest(
            Actor.UserId, AuditActorKind.User, action, "AuthorizedEmail", row.AuthorizedEmailId,
            MetadataJson: metadata), cancellationToken);
    }

    private static string Json(Guid? value) => value is null ? "null" : $"\"{value}\"";

    private static ObjectResult Bad(string title) =>
        AuthController.ProblemResult(400, ApiErrorCodes.InvalidInput, title);

    private static ObjectResult Conflict(string title) =>
        AuthController.ProblemResult(409, AccountErrorCodes.Conflict, title);
}
