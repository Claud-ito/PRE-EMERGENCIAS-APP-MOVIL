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
    /// <summary>POST: cuenta cuántas cuentas del filtro actual se pueden eliminar (solo Inactivas).</summary>
    public const string BulkDeletePreview = Base + "/bulk-delete/preview";
    /// <summary>POST: elimina las cuentas Inactivas del filtro actual; las Activas se conservan.</summary>
    public const string BulkDelete = Base + "/bulk-delete";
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
    /// <summary>Administrativo con un correo que no es institucional UNIVALLE.</summary>
    public const string EmailNotInstitutional = "email_not_institutional";
    /// <summary>Comunidad con un correo que figura en Correos Administrativos Autorizados.</summary>
    public const string EmailReservedForAdministrative = "email_reserved_for_administrative";
    public const string EmailAlreadyRegistered = "email_already_registered";
    public const string UsernameTaken = "username_taken";
    public const string RoleRequired = "administrative_role_required";
    public const string CodeAttemptsExhausted = "verification_attempts_exhausted";
    /// <summary>El correo pertenece a una cuenta Comunidad: debe eliminarse antes de autorizarlo.</summary>
    public const string EmailHasCommunityAccount = "email_has_community_account";
    /// <summary>El resultado del filtro cambió entre la vista previa y la confirmación del borrado masivo.</summary>
    public const string BulkDeleteChanged = "bulk_delete_changed";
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
/// Inicia el registro. Comunidad: la cuenta se crea de inmediato (200 + <see cref="LoginResponse"/>), sin código.
/// Administrativo: correo institucional autorizado y <see cref="Role"/> entre sus roles autorizados; responde
/// 202 + <see cref="RegistrationPendingResponse"/> y la cuenta se crea al confirmar el código.
/// Los errores son ProblemDetails con <c>title</c> listo para mostrarse y <c>code</c> de <see cref="AccountErrorCodes"/>;
/// el 429 de reenvío incluye además <c>resendAvailableAtUtc</c>.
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

/// <summary>Filtro del listado de Usuarios; el borrado masivo se aplica exactamente a este resultado.</summary>
public sealed record UserListFilter(
    UserStatusFilter Status = UserStatusFilter.All,
    UserRole? Role = null,
    string? Email = null);

/// <summary>
/// Vista previa de "Eliminar Todos": <see cref="Eligible"/> son las cuentas Inactivas que se borrarían;
/// <see cref="NotEligible"/> son las Activas (o la propia) que se conservan.
/// </summary>
public sealed record UserBulkDeletePreview(int Total, int Eligible, int NotEligible, string Message);

/// <summary>Confirmación de "Eliminar Todos". <see cref="ConfirmedEligible"/> debe coincidir con la vista previa.</summary>
public sealed record UserBulkDeleteRequest(UserListFilter Filter, int ConfirmedEligible);

public sealed record UserBulkDeleteResult(int Deleted, int Kept, string Message);

