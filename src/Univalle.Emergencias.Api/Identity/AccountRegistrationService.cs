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

    /// <summary>Dominios de correo institucional (por ejemplo, <c>univalle.edu</c>). Vacío: no se restringe el dominio.</summary>
    public List<string> InstitutionalEmailDomains { get; set; } = [];
    public int CodeLifetimeMinutes { get; set; } = 15;
    public int ResendCooldownSeconds { get; set; } = 60;
    public int MaxFailedAttempts { get; set; } = 5;

    public bool IsInstitutional(string email)
    {
        if (InstitutionalEmailDomains.Count == 0) return true;
        var at = email.LastIndexOf('@');
        if (at < 0) return false;
        var domain = email[(at + 1)..].Trim().ToLowerInvariant();
        return InstitutionalEmailDomains.Any(x =>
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

public abstract record RegistrationResult
{
    public sealed record Pending(RegistrationPendingResponse Value) : RegistrationResult;
    public sealed record Completed(LoginResponse Value) : RegistrationResult;
    public sealed record Failed(int Status, string Code, string Title) : RegistrationResult;
}

/// <summary>
/// RF01/RF02: registro de autoservicio confirmado con un código temporal de un solo uso.
/// La cuenta solo se crea al confirmar el código; la cuenta administrativa exige además que el
/// correo y el rol figuren en la lista autorizada por SySO/Mantenimiento.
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

        var role = UserRole.ComunidadTestigo;
        if (request.Kind == AccountKind.Administrativo)
        {
            var authorization = await AuthorizationFailureAsync(normalizedEmail, request.Role, cancellationToken);
            if (authorization is not null) return authorization;
            role = request.Role!.Value;
        }
        else if (request.Role is not null && request.Role != UserRole.ComunidadTestigo)
        {
            return new RegistrationResult.Failed(403, AccountErrorCodes.RoleNotAuthorized,
                "Una cuenta de Comunidad no puede elegir un rol administrativo.");
        }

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
            return Conflict("El nombre de usuario está reservado por otro registro en curso.");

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
                "El código venció. Pide uno nuevo.");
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
            return new RegistrationResult.Failed(400, AccountErrorCodes.InvalidCode, exhausted
                ? "Se agotaron los intentos. Vuelve a registrarte para recibir otro código."
                : "El código no es correcto.");
        }

        // La autorización administrativa se vuelve a comprobar al crear la cuenta.
        if (pending.Role != UserRole.ComunidadTestigo)
        {
            var authorization = await AuthorizationFailureAsync(normalizedEmail, pending.Role, cancellationToken);
            if (authorization is not null)
            {
                db.PendingRegistrations.Remove(pending);
                await db.SaveChangesAsync(cancellationToken);
                return authorization;
            }
        }
        var duplicate = await DuplicateAsync(normalizedEmail, pending.NormalizedUsername, cancellationToken);
        if (duplicate is not null)
        {
            db.PendingRegistrations.Remove(pending);
            await db.SaveChangesAsync(cancellationToken);
            return duplicate;
        }

        var user = new UserAccount
        {
            UserId = Guid.CreateVersion7(now),
            Username = pending.Username,
            NormalizedUsername = pending.NormalizedUsername,
            Email = pending.Email,
            NormalizedEmail = pending.NormalizedEmail,
            // No se pide nombre legal: la identidad visible es el nombre de usuario.
            FullName = pending.Username,
            Role = pending.Role,
            PasswordSalt = pending.PasswordSalt,
            PasswordHash = pending.PasswordHash,
            PasswordIterations = pending.PasswordIterations,
            EmailVerifiedAtUtc = now,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Users.Add(user);
        db.PendingRegistrations.Remove(pending);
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

    private async Task<RegistrationResult.Failed?> AuthorizationFailureAsync(
        string normalizedEmail, UserRole? role, CancellationToken cancellationToken)
    {
        if (role is null || role == UserRole.ComunidadTestigo || !AuthorizedRoles.Administrative.Contains(role.Value))
            return new(400, ApiErrorCodes.InvalidInput, "Elige el rol administrativo que vas a registrar.");
        var authorized = await db.AuthorizedEmails.AsNoTracking().SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalizedEmail, cancellationToken);
        if (authorized is null)
            return new(403, AccountErrorCodes.EmailNotAuthorized,
                "Este correo no está autorizado para una cuenta administrativa. Consulta con SySO o Mantenimiento.");
        if (!authorized.GetRoles().Contains(role.Value))
            return new(403, AccountErrorCodes.RoleNotAuthorized,
                "Este correo no está autorizado para el rol elegido.");
        return null;
    }

    private async Task<RegistrationResult.Failed?> DuplicateAsync(
        string normalizedEmail, string normalizedUsername, CancellationToken cancellationToken)
    {
        if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken))
            return Conflict("El correo ya está registrado.");
        if (await db.Users.AnyAsync(x => x.NormalizedUsername == normalizedUsername, cancellationToken))
            return Conflict("El nombre de usuario ya existe.");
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

    private RegistrationResult.Failed TooSoon(PendingRegistration pending) =>
        new(429, AccountErrorCodes.ResendTooSoon,
            $"Espera hasta {pending.LastCodeSentAtUtc.AddSeconds(Settings.ResendCooldownSeconds):O} para pedir otro código.");

    private static RegistrationResult.Failed Bad(string title) =>
        new(400, ApiErrorCodes.InvalidInput, title);

    private static RegistrationResult.Failed Conflict(string title) =>
        new(409, AccountErrorCodes.Conflict, title);

    private static RegistrationResult.Failed NotFoundRegistration() =>
        new(404, AccountErrorCodes.RegistrationNotFound,
            "No hay un registro pendiente para ese correo. Regístrate de nuevo.");
}
