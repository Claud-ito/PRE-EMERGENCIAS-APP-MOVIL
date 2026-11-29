using Univalle.Emergencias.Contracts.Common;

namespace Univalle.Emergencias.Contracts.Identity;

public static class AuthRoutes
{
    public const string Base = ApiRoutes.ApiV1 + "/auth";
    public const string Login = Base + "/login";
    public const string Me = Base + "/me";
    public const string MyStatus = Base + "/me/status";
    public const string Logout = Base + "/logout";
    public const string Register = Base + "/register";
    public const string VerifyRegistration = Base + "/register/verify";
    public const string ResendRegistrationCode = Base + "/register/resend";
}

public static class UserRoutes
{
    public const string Base = ApiRoutes.ApiV1 + "/users";
}

public static class AuthorizedEmailRoutes
{
    public const string Base = ApiRoutes.ApiV1 + "/authorized-emails";
}

public static class AccountErrorCodes
{
    public const string EmailNotAuthorized = "email_not_authorized";
    public const string RoleNotAuthorized = "role_not_authorized";
    public const string InvalidCode = "invalid_verification_code";
    public const string CodeExpired = "verification_code_expired";
    public const string RegistrationNotFound = "registration_not_found";
    public const string ResendTooSoon = "verification_code_resend_too_soon";
    public const string EmailSenderUnavailable = "email_sender_unavailable";
    public const string AccountNotInactive = "account_not_inactive";
    public const string Conflict = "user_conflict";
}

/// <summary>RF01: el ingreso usa correo y contraseña.</summary>
public sealed record LoginRequest(string? Email, string? Password);

public sealed record SessionUser(
    Guid UserId,
    string Username,
    string FullName,
    UserRole Role,
    IReadOnlyList<string> Permissions,
    string Email = "",
    bool IsActive = true);

public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    SessionUser User);

public sealed record CurrentSessionResponse(SessionUser User, DateTimeOffset ServerTimeUtc);

/// <summary>Comunidad: correo de cualquier proveedor. Administrativo: correo autorizado por SySO/Mantenimiento.</summary>
public enum AccountKind
{
    Comunidad,
    Administrativo
}

/// <summary>
/// Inicia el registro. Para Administrativo, <see cref="Role"/> debe figurar entre los roles autorizados del correo.
/// La cuenta se crea al confirmar el código enviado al correo.
/// </summary>
public sealed record RegisterAccountRequest(
    string? Email,
    string? Username,
    string? Password,
    AccountKind Kind,
    UserRole? Role = null);

public sealed record RegistrationPendingResponse(
    string Email,
    DateTimeOffset CodeExpiresAtUtc,
    DateTimeOffset ResendAvailableAtUtc);

public sealed record VerifyRegistrationRequest(string? Email, string? Code);

public sealed record ResendRegistrationCodeRequest(string? Email);

/// <summary>RF03: estado personal; Inactiva no bloquea el ingreso.</summary>
public sealed record UpdateMyStatusRequest(bool IsActive);

public sealed record UserView(
    Guid UserId,
    string Username,
    string Email,
    UserRole Role,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? MarkedInactiveAtUtc);

/// <summary>Filtro de estado del listado de cuentas (RF03).</summary>
public enum UserStatusFilter
{
    All,
    Active,
    Inactive
}

/// <summary>Correo institucional autorizado de antemano para registrar una cuenta administrativa (RF02).</summary>
public sealed record AuthorizedEmailView(
    Guid AuthorizedEmailId,
    string Email,
    IReadOnlyList<UserRole> Roles,
    Guid? ModuleId,
    Guid? BrigadeId,
    Guid? RegisteredUserId,
    string? RegisteredUsername,
    UserRole? RegisteredRole,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record AuthorizedEmailInput(
    string? Email,
    IReadOnlyList<UserRole>? Roles,
    Guid? ModuleId = null,
    Guid? BrigadeId = null);
