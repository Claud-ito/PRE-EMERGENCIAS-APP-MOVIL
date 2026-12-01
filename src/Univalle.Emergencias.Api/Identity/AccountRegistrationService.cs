using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Identity;

/// <summary>Parámetros del registro (sección <c>Registration</c>).</summary>
public sealed class RegistrationSettings
{
    public const string Section = "Registration";

    public const string DefaultInstitutionalDomain = "univalle.edu";

    /// <summary>
    /// Dominios aceptados para cuentas administrativas. Vacío equivale a <c>univalle.edu</c>; Development
    /// añade dominios de ensayo.
    /// </summary>
    public List<string> InstitutionalEmailDomains { get; set; } = [];
    public int CodeLifetimeMinutes { get; set; } = 10;
    public int ResendCooldownSeconds { get; set; } = 60;
    public int MaxFailedAttempts { get; set; } = 5;

    public IReadOnlyList<string> EffectiveDomains =>
        InstitutionalEmailDomains.Count == 0 ? [DefaultInstitutionalDomain] : InstitutionalEmailDomains;

    public bool IsInstitutional(string email)
    {
        var at = email.LastIndexOf('@');
        if (at < 0) return false;
        var domain = email[(at + 1)..].Trim().ToLowerInvariant();
        return EffectiveDomains.Any(x =>
        {
            var allowed = x.Trim().TrimStart('@').ToLowerInvariant();
            return domain == allowed || domain.EndsWith("." + allowed, StringComparison.Ordinal);
        });
    }
}

public static class AccountValidation
{
    private static readonly Regex UsernamePattern =
        new("^[A-Za-z0-9._-]{3,50}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Normalize(string value) => value.Trim().ToUpperInvariant();

    public static string? Username(string? username) =>
        username is not null && UsernamePattern.IsMatch(username.Trim())
            ? null
            : "El nombre de usuario debe tener 3 a 50 caracteres: letras, números, punto, guion o guion bajo.";

    public static string? Email(string? email)
    {
        var clean = email?.Trim();
        return !string.IsNullOrEmpty(clean) && clean.Length <= 254
            && MailAddress.TryCreate(clean, out var address)
            && string.Equals(address.Address, clean, StringComparison.OrdinalIgnoreCase)
            ? null
            : "Escribe un correo válido de hasta 254 caracteres.";
    }

    public static string? Password(string? password) =>
        password is not null && password.Length is >= 12 and <= 128 && !string.IsNullOrWhiteSpace(password)
            ? null
            : "La contraseña debe tener entre 12 y 128 caracteres.";

    public static bool IsDuplicate(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 }
        || exception.InnerException?.GetType().Name == "SqliteException"
            && exception.InnerException.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase);
}

public static class RoleNames
{
    public static string Display(UserRole role) => role switch
    {
        UserRole.ComunidadTestigo => "Comunidad",
        UserRole.LiderBrigada => "Líder de brigada",
        UserRole.Medico => "Médico",
        _ => role.ToString()
    };
}

public abstract record RegistrationResult
{
    public sealed record Pending(RegistrationPendingResponse Value) : RegistrationResult;
    public sealed record Completed(LoginResponse Value) : RegistrationResult;
    public sealed record Failed(int Status, string Code, string Title, DateTimeOffset? ResendAvailableAtUtc = null) : RegistrationResult;
}

/// <summary>
/// RF01/RF02 (Sprint 3): Comunidad se registra al instante con cualquier correo que no esté reservado
/// para una cuenta administrativa. Administrativo usa un correo institucional autorizado y confirma un
/// código de 6 dígitos (10 minutos, un solo uso, un minuto entre envíos y un máximo de intentos); el rol
/// solo puede ser uno de los autorizados por SySO/Mantenimiento.
/// </summary>
public sealed class AccountRegistrationService(
    AppDbContext db,
    IServerClock clock,
    IAuditTrail audit,
    SessionService sessions,
    IVerificationEmailSender emailSender,
    IOptions<RegistrationSettings> options,
    ILogger<AccountRegistrationService> logger)
{
    private RegistrationSettings Settings => options.Value;

    public async Task<RegistrationResult> StartAsync(
        RegisterAccountRequest request, CancellationToken cancellationToken = default)
    {
        var error = AccountValidation.Email(request.Email)
            ?? AccountValidation.Username(request.Username)
            ?? AccountValidation.Password(request.Password);
        if (error is not null) return Bad(error);
        if (!Enum.IsDefined(request.Kind)) return Bad("Elige Comunidad o Administrativo.");

        var email = request.Email!.Trim();
        var username = request.Username!.Trim();
        var normalizedEmail = AccountValidation.Normalize(email);
        var normalizedUsername = AccountValidation.Normalize(username);

        if (request.Kind == AccountKind.Comunidad)
            return await RegisterCommunityAsync(request, email, username, normalizedEmail, normalizedUsername, cancellationToken);

        if (!Settings.IsInstitutional(email))
            return new RegistrationResult.Failed(400, AccountErrorCodes.EmailNotInstitutional,
                $"Para una cuenta administrativa solo se aceptan correos institucionales UNIVALLE (@{Settings.EffectiveDomains[0]}). " +
                "Si no tienes uno, regístrate como Comunidad.");
        var authorization = await AuthorizationFailureAsync(normalizedEmail, request.Role, cancellationToken);
        if (authorization is not null) return authorization;
        var role = request.Role!.Value;

        var duplicate = await DuplicateAsync(normalizedEmail, normalizedUsername, cancellationToken);
        if (duplicate is not null) return duplicate;

        var now = clock.UtcNow.ToUniversalTime();
        var pending = await db.PendingRegistrations.SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalizedEmail, cancellationToken);
        if (pending is not null && now < pending.LastCodeSentAtUtc.AddSeconds(Settings.ResendCooldownSeconds))
            return TooSoon(pending);
        // La vigencia se compara en memoria para que la consulta funcione igual en SQL Server y SQLite.
        var reservations = await db.PendingRegistrations.AsNoTracking()
            .Where(x => x.NormalizedUsername == normalizedUsername && x.NormalizedEmail != normalizedEmail)
            .Select(x => x.CodeExpiresAtUtc).ToListAsync(cancellationToken);
        if (reservations.Any(expiresAt => expiresAt > now))
            return new RegistrationResult.Failed(409, AccountErrorCodes.UsernameTaken,
                "Ese nombre de usuario está reservado por otro registro en curso. Elige otro.");

        if (pending is null)
        {
            pending = new PendingRegistration
            {
                PendingRegistrationId = Guid.CreateVersion7(now),
                NormalizedEmail = normalizedEmail,
                CreatedAtUtc = now
            };
            db.PendingRegistrations.Add(pending);
        }
        pending.Email = email;
        pending.Username = username;
        pending.NormalizedUsername = normalizedUsername;
        pending.Role = role;
        (pending.PasswordSalt, pending.PasswordHash, pending.PasswordIterations) =
            PasswordCredentials.Create(request.Password!);
        var code = IssueCode(pending, now);

        try
        {
            await emailSender.SendVerificationCodeAsync(
                email, username, code, pending.CodeExpiresAtUtc, cancellationToken);
        }
        catch (VerificationEmailUnavailableException ex)
        {
            logger.LogError(ex, "No se pudo enviar el código de verificación.");
            db.ChangeTracker.Clear();
            return new RegistrationResult.Failed(503, AccountErrorCodes.EmailSenderUnavailable,
                "No se pudo enviar el código de verificación. Intenta más tarde.");
        }
        try
        {
            await audit.RecordAsync(new AuditWriteRequest(
                null, AuditActorKind.System, "registration.code-sent",
                "PendingRegistration", pending.PendingRegistrationId), cancellationToken);
        }
        catch (DbUpdateException ex) when (AccountValidation.IsDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return Conflict("Ya hay un registro en curso para ese correo. Espera el código o pide otro.");
        }
        return Pending(pending);
    }

    public async Task<RegistrationResult> ResendAsync(
        ResendRegistrationCodeRequest request, CancellationToken cancellationToken = default)
    {
        var error = AccountValidation.Email(request.Email);
        if (error is not null) return Bad(error);
        var normalizedEmail = AccountValidation.Normalize(request.Email!);
        var pending = await db.PendingRegistrations.SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalizedEmail, cancellationToken);
        if (pending is null) return NotFoundRegistration();
        var now = clock.UtcNow.ToUniversalTime();
        if (now < pending.LastCodeSentAtUtc.AddSeconds(Settings.ResendCooldownSeconds))
            return TooSoon(pending);
        var code = IssueCode(pending, now);
        try
        {
            await emailSender.SendVerificationCodeAsync(
                pending.Email, pending.Username, code, pending.CodeExpiresAtUtc, cancellationToken);
        }
        catch (VerificationEmailUnavailableException ex)
        {
            logger.LogError(ex, "No se pudo reenviar el código de verificación.");
            db.ChangeTracker.Clear();
            return new RegistrationResult.Failed(503, AccountErrorCodes.EmailSenderUnavailable,
                "No se pudo enviar el código de verificación. Intenta más tarde.");
        }
        await audit.RecordAsync(new AuditWriteRequest(
            null, AuditActorKind.System, "registration.code-resent",
            "PendingRegistration", pending.PendingRegistrationId), cancellationToken);
        return Pending(pending);
    }

    public async Task<RegistrationResult> VerifyAsync(
        VerifyRegistrationRequest request, CancellationToken cancellationToken = default)
    {
        var error = AccountValidation.Email(request.Email);
        if (error is not null) return Bad(error);
        var code = request.Code?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length != 6 || !code.All(char.IsAsciiDigit))
            return Bad("El código tiene 6 dígitos.");

        var normalizedEmail = AccountValidation.Normalize(request.Email!);
        var pending = await db.PendingRegistrations.SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalizedEmail, cancellationToken);
        if (pending is null) return NotFoundRegistration();

        var now = clock.UtcNow.ToUniversalTime();
        if (now >= pending.CodeExpiresAtUtc)
            return new RegistrationResult.Failed(410, AccountErrorCodes.CodeExpired,
                $"El código venció (dura {Settings.CodeLifetimeMinutes} minutos). Pulsa Reenviar código para recibir otro.");
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(HashCode(pending.PendingRegistrationId, code)),
                Encoding.ASCII.GetBytes(pending.CodeHash)))
        {
            pending.FailedAttempts++;
            var exhausted = pending.FailedAttempts >= Settings.MaxFailedAttempts;
            if (exhausted) db.PendingRegistrations.Remove(pending);
            await audit.RecordAsync(new AuditWriteRequest(
                null, AuditActorKind.System, exhausted ? "registration.code-exhausted" : "registration.code-rejected",
                "PendingRegistration", pending.PendingRegistrationId), cancellationToken);
            if (exhausted)
                return new RegistrationResult.Failed(400, AccountErrorCodes.CodeAttemptsExhausted,
                    "Se agotaron los intentos. Vuelve a llenar el registro para recibir un código nuevo.");
            var left = Settings.MaxFailedAttempts - pending.FailedAttempts;
            return new RegistrationResult.Failed(400, AccountErrorCodes.InvalidCode,
                $"El código no es correcto. Revisa el último correo recibido; te quedan {left} intento{(left == 1 ? "" : "s")}.");
        }

        // La autorización administrativa se vuelve a comprobar al crear la cuenta.
        var authorization = await AuthorizationFailureAsync(normalizedEmail, pending.Role, cancellationToken);
        if (authorization is not null)
        {
            db.PendingRegistrations.Remove(pending);
            await db.SaveChangesAsync(cancellationToken);
            return authorization;
        }
        var duplicate = await DuplicateAsync(normalizedEmail, pending.NormalizedUsername, cancellationToken);
        if (duplicate is not null)
        {
            db.PendingRegistrations.Remove(pending);
            await db.SaveChangesAsync(cancellationToken);
            return duplicate;
        }

        var user = NewUser(pending.Username, pending.NormalizedUsername, pending.Email, pending.NormalizedEmail,
            pending.Role, (pending.PasswordSalt, pending.PasswordHash, pending.PasswordIterations), now, verified: true);
        return await CreateAccountAsync(user, pending, cancellationToken);
    }

    /// <summary>Comunidad: sin código. El correo no puede figurar entre los autorizados para cuentas administrativas.</summary>
    private async Task<RegistrationResult> RegisterCommunityAsync(
        RegisterAccountRequest request, string email, string username,
        string normalizedEmail, string normalizedUsername, CancellationToken cancellationToken)
    {
        if (request.Role is not null && request.Role != UserRole.ComunidadTestigo)
            return new RegistrationResult.Failed(403, AccountErrorCodes.RoleNotAuthorized,
                "Una cuenta de Comunidad no puede elegir un rol administrativo. Elige Administrativo si tu correo está autorizado.");
        if (await IsReservedForAdministrativeAsync(normalizedEmail, cancellationToken))
            return new RegistrationResult.Failed(409, AccountErrorCodes.EmailReservedForAdministrative,
                "Este correo está autorizado para una cuenta administrativa. Regístrate como Administrativo con el rol asignado.");
        var duplicate = await DuplicateAsync(normalizedEmail, normalizedUsername, cancellationToken);
        if (duplicate is not null) return duplicate;
        var now = clock.UtcNow.ToUniversalTime();
        var reserved = await db.PendingRegistrations.AsNoTracking()
            .Where(x => x.NormalizedUsername == normalizedUsername || x.NormalizedEmail == normalizedEmail)
            .Select(x => x.CodeExpiresAtUtc).ToListAsync(cancellationToken);
        if (reserved.Any(expiresAt => expiresAt > now))
            return new RegistrationResult.Failed(409, AccountErrorCodes.UsernameTaken,
                "Ese correo o nombre de usuario está reservado por otro registro en curso. Elige otro.");

        var user = NewUser(username, normalizedUsername, email, normalizedEmail, UserRole.ComunidadTestigo,
            PasswordCredentials.Create(request.Password!), now, verified: false);
        return await CreateAccountAsync(user, null, cancellationToken);
    }

    private async Task<RegistrationResult> CreateAccountAsync(
        UserAccount user, PendingRegistration? pending, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Users.Add(user);
        if (pending is not null) db.PendingRegistrations.Remove(pending);
        // Los registros vencidos de otras personas no deben bloquear el correo ni el nombre de usuario.
        var stale = await db.PendingRegistrations
            .Where(x => x.NormalizedEmail == user.NormalizedEmail || x.NormalizedUsername == user.NormalizedUsername)
            .ToListAsync(cancellationToken);
        db.PendingRegistrations.RemoveRange(stale.Where(x => x != pending));
        try
        {
            await audit.RecordAsync(new AuditWriteRequest(
                user.UserId, AuditActorKind.User, "user.register", "UserAccount", user.UserId,
                MetadataJson: $"{{\"role\":\"{user.Role}\"}}"), cancellationToken);
        }
        catch (DbUpdateException ex) when (AccountValidation.IsDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return Conflict("El correo o el nombre de usuario ya está registrado.");
        }
        if (user.Role == UserRole.LiderBrigada)
            await new ConfirmedBrigadeLeader(db, clock).RecordAsync(user.UserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RegistrationResult.Completed(
            await sessions.CreateSessionAsync(user, "auth.login", cancellationToken));
    }

    private static UserAccount NewUser(
        string username, string normalizedUsername, string email, string normalizedEmail, UserRole role,
        (byte[] Salt, byte[] Hash, int Iterations) password, DateTimeOffset now, bool verified) => new()
    {
        UserId = Guid.CreateVersion7(now),
        Username = username,
        NormalizedUsername = normalizedUsername,
        Email = email,
        NormalizedEmail = normalizedEmail,
        // No se pide nombre legal: la identidad visible es el nombre de usuario.
        FullName = username,
        Role = role,
        PasswordSalt = password.Salt,
        PasswordHash = password.Hash,
        PasswordIterations = password.Iterations,
        EmailVerifiedAtUtc = verified ? now : null,
        CreatedAtUtc = now,
        UpdatedAtUtc = now
    };

    /// <summary>Un correo con roles autorizados solo puede abrir una cuenta Administrativa.</summary>
    private async Task<bool> IsReservedForAdministrativeAsync(string normalizedEmail, CancellationToken cancellationToken)
    {
        var row = await db.AuthorizedEmails.AsNoTracking()
            .SingleOrDefaultAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken);
        return row is not null && row.GetRoles().Count > 0;
    }

    private async Task<RegistrationResult.Failed?> AuthorizationFailureAsync(
        string normalizedEmail, UserRole? role, CancellationToken cancellationToken)
    {
        if (role is null || role == UserRole.ComunidadTestigo || !AuthorizedRoles.Administrative.Contains(role.Value))
            return new(400, AccountErrorCodes.RoleRequired, "Elige el rol administrativo que SySO/Mantenimiento autorizó para tu correo.");
        var authorized = await db.AuthorizedEmails.AsNoTracking().SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalizedEmail, cancellationToken);
        if (authorized is null)
            return new(403, AccountErrorCodes.EmailNotAuthorized,
                "Este correo no está autorizado para una cuenta administrativa. Consulta con SySO o Mantenimiento.");
        var roles = authorized.GetRoles();
        if (!roles.Contains(role.Value))
            return new(403, AccountErrorCodes.RoleNotAuthorized, roles.Count == 0
                ? "Este correo ya no tiene roles autorizados. Consulta con SySO o Mantenimiento."
                : $"Este correo no está autorizado para el rol elegido. Rol autorizado: {string.Join(", ", roles.Select(RoleNames.Display))}.");
        return null;
    }

    private async Task<RegistrationResult.Failed?> DuplicateAsync(
        string normalizedEmail, string normalizedUsername, CancellationToken cancellationToken)
    {
        if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken))
            return new(409, AccountErrorCodes.EmailAlreadyRegistered,
                "Ese correo ya tiene una cuenta. Inicia sesión o, si necesitas un rol administrativo, marca tu cuenta como Inactiva y pide a SySO/Mantenimiento que la elimine.");
        if (await db.Users.AnyAsync(x => x.NormalizedUsername == normalizedUsername, cancellationToken))
            return new(409, AccountErrorCodes.UsernameTaken, "Ese nombre de usuario ya existe. Elige otro.");
        return null;
    }

    private string IssueCode(PendingRegistration pending, DateTimeOffset now)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        pending.CodeHash = HashCode(pending.PendingRegistrationId, code);
        pending.CodeExpiresAtUtc = now.AddMinutes(Settings.CodeLifetimeMinutes);
        pending.LastCodeSentAtUtc = now;
        pending.FailedAttempts = 0;
        return code;
    }

    private static string HashCode(Guid pendingId, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{pendingId:N}:{code}")));

    private RegistrationResult.Pending Pending(PendingRegistration pending) =>
        new(new RegistrationPendingResponse(pending.Email, pending.CodeExpiresAtUtc,
            pending.LastCodeSentAtUtc.AddSeconds(Settings.ResendCooldownSeconds)));

    private RegistrationResult.Failed TooSoon(PendingRegistration pending)
    {
        var available = pending.LastCodeSentAtUtc.AddSeconds(Settings.ResendCooldownSeconds);
        var seconds = Math.Max(1, (int)Math.Ceiling((available - clock.UtcNow).TotalSeconds));
        return new(429, AccountErrorCodes.ResendTooSoon,
            $"Ya enviamos un código. Podrás pedir otro en {seconds} segundo{(seconds == 1 ? "" : "s")}.", available);
    }

    private static RegistrationResult.Failed Bad(string title) =>
        new(400, ApiErrorCodes.InvalidInput, title);

    private static RegistrationResult.Failed Conflict(string title) =>
        new(409, AccountErrorCodes.Conflict, title);

    private static RegistrationResult.Failed NotFoundRegistration() =>
        new(404, AccountErrorCodes.RegistrationNotFound,
            "No hay un registro pendiente para ese correo. Regístrate de nuevo.");
}
