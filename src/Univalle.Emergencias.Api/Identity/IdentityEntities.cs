using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Univalle.Emergencias.Contracts.Identity;

namespace Univalle.Emergencias.Api.Identity;

public sealed class UserAccount
{
    public Guid UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string NormalizedUsername { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    // Written by the identity verification flow after proof of mailbox ownership.
    public string? ConfirmedNormalizedEmail { get; set; }
    public string NormalizedEmail { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    /// <summary>RF03: estado personal elegido por el titular. Inactiva no bloquea el ingreso.</summary>
    public bool IsActive { get; set; } = true;
    public byte[] PasswordSalt { get; set; } = [];
    public byte[] PasswordHash { get; set; } = [];
    public int PasswordIterations { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    /// <summary>Momento en que el titular marcó la cuenta como Inactiva.</summary>
    public DateTimeOffset? DeactivatedAtUtc { get; set; }
    public DateTimeOffset? EmailVerifiedAtUtc { get; set; }

    /// <summary>
    /// Cuenta eliminada por SySO/Mantenimiento. Se conserva solo la referencia histórica mínima
    /// (identificador y nombre de usuario); no puede iniciar sesión ni aparece en el listado.
    /// </summary>
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public List<UserSession> Sessions { get; set; } = [];
}

public sealed class UserSession
{
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public UserAccount User { get; set; } = null!;
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
}

public sealed class UserAccountConfiguration : IEntityTypeConfiguration<UserAccount>
{
    public void Configure(EntityTypeBuilder<UserAccount> entity)
    {
        entity.ToTable("Users");
        entity.HasKey(x => x.UserId);
        entity.Property(x => x.UserId).ValueGeneratedNever();
        entity.Property(x => x.Username).HasMaxLength(50).IsRequired();
        entity.Property(x => x.NormalizedUsername).HasMaxLength(50).IsRequired();
        entity.Property(x => x.Email).HasMaxLength(254).IsRequired();
        entity.Property(x => x.NormalizedEmail).HasMaxLength(254).IsRequired();
        entity.Property(x => x.FullName).HasMaxLength(150).IsRequired();
        entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.PasswordSalt).HasMaxLength(16).IsRequired();
        entity.Property(x => x.PasswordHash).HasMaxLength(32).IsRequired();
        entity.HasIndex(x => x.NormalizedUsername).IsUnique();
        entity.HasIndex(x => x.NormalizedEmail).IsUnique();
        entity.HasIndex(x => new { x.DeletedAtUtc, x.Role, x.IsActive });
    }
}

public sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> entity)
    {
        entity.ToTable("UserSessions");
        entity.HasKey(x => x.SessionId);
        entity.Property(x => x.SessionId).ValueGeneratedNever();
        entity.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
        entity.HasIndex(x => x.TokenHash).IsUnique();
        entity.HasIndex(x => new { x.UserId, x.ExpiresAtUtc });
        entity.HasOne(x => x.User).WithMany(x => x.Sessions)
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Registro iniciado y pendiente de confirmar con el código enviado al correo (RF01).</summary>
public sealed class PendingRegistration
{
    public Guid PendingRegistrationId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string NormalizedUsername { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public byte[] PasswordSalt { get; set; } = [];
    public byte[] PasswordHash { get; set; } = [];
    public int PasswordIterations { get; set; }

    /// <summary>Hash del código de un solo uso; el código nunca se guarda en texto claro.</summary>
    public string CodeHash { get; set; } = string.Empty;
    public DateTimeOffset CodeExpiresAtUtc { get; set; }
    public DateTimeOffset LastCodeSentAtUtc { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// Correo institucional que SySO/Mantenimiento autoriza antes del registro administrativo (RF02),
/// con los roles que puede registrar y su vínculo opcional con módulo/brigada.
/// </summary>
public sealed class AuthorizedEmail
{
    public string? LeaderModuleCode { get; set; }
    public Guid AuthorizedEmailId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;

    /// <summary>Roles separados por coma. Vacío solo cuando se revocó al eliminar la cuenta y se conserva el vínculo.</summary>
    public string Roles { get; set; } = string.Empty;
    public Guid? ModuleId { get; set; }
    public Guid? BrigadeId { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public IReadOnlyList<UserRole> GetRoles() => AuthorizedRoles.Parse(Roles);
    public void SetRoles(IEnumerable<UserRole> roles) => Roles = AuthorizedRoles.Format(roles);
}

public static class AuthorizedRoles
{
    /// <summary>Roles administrativos que puede autorizar SySO/Mantenimiento.</summary>
    public static readonly IReadOnlySet<UserRole> Administrative = new HashSet<UserRole>
    {
        UserRole.SySO, UserRole.Mantenimiento, UserRole.LiderBrigada, UserRole.Brigadista, UserRole.Medico
    };

    public static IReadOnlyList<UserRole> Parse(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => Enum.TryParse<UserRole>(x, out var role) ? role : (UserRole?)null)
                .Where(x => x is not null && Administrative.Contains(x.Value))
                .Select(x => x!.Value).Distinct().OrderBy(x => x).ToList();

    public static string Format(IEnumerable<UserRole> roles) =>
        string.Join(',', roles.Where(Administrative.Contains).Distinct().OrderBy(x => x));
}

public sealed class PendingRegistrationConfiguration : IEntityTypeConfiguration<PendingRegistration>
{
    public void Configure(EntityTypeBuilder<PendingRegistration> entity)
    {
        entity.ToTable("PendingRegistrations");
        entity.HasKey(x => x.PendingRegistrationId);
        entity.Property(x => x.PendingRegistrationId).ValueGeneratedNever();
        entity.Property(x => x.Email).HasMaxLength(254).IsRequired();
        entity.Property(x => x.NormalizedEmail).HasMaxLength(254).IsRequired();
        entity.Property(x => x.Username).HasMaxLength(50).IsRequired();
        entity.Property(x => x.NormalizedUsername).HasMaxLength(50).IsRequired();
        entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.PasswordSalt).HasMaxLength(16).IsRequired();
        entity.Property(x => x.PasswordHash).HasMaxLength(32).IsRequired();
        entity.Property(x => x.CodeHash).HasMaxLength(64).IsRequired();
        entity.HasIndex(x => x.NormalizedEmail).IsUnique();
        entity.HasIndex(x => x.CodeExpiresAtUtc);
    }
}

public sealed class AuthorizedEmailConfiguration : IEntityTypeConfiguration<AuthorizedEmail>
{
    public void Configure(EntityTypeBuilder<AuthorizedEmail> entity)
    {
        entity.ToTable("AuthorizedEmails");
        entity.Property(x => x.LeaderModuleCode).HasMaxLength(30);
        entity.HasIndex(x => x.LeaderModuleCode).IsUnique();
        entity.HasKey(x => x.AuthorizedEmailId);
        entity.Property(x => x.AuthorizedEmailId).ValueGeneratedNever();
        entity.Property(x => x.Email).HasMaxLength(254).IsRequired();
        entity.Property(x => x.NormalizedEmail).HasMaxLength(254).IsRequired();
        entity.Property(x => x.Roles).HasMaxLength(200).IsRequired();
        entity.HasIndex(x => x.NormalizedEmail).IsUnique();
        entity.HasIndex(x => x.BrigadeId);
        entity.HasIndex(x => x.ModuleId);
    }
}
