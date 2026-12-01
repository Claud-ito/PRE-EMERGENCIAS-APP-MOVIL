using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;

namespace Univalle.Emergencias.Api.Suggestions;

public sealed class IncidentSuggestion
{
    public Guid SuggestionId { get; set; }
    public Guid IncidentId { get; set; }
    public Incident Incident { get; set; } = null!;
    public Guid AuthorUserId { get; set; }
    public UserAccount Author { get; set; } = null!;
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class IncidentSuggestionConfiguration : IEntityTypeConfiguration<IncidentSuggestion>
{
    public void Configure(EntityTypeBuilder<IncidentSuggestion> entity)
    {
        entity.ToTable("IncidentSuggestions");
        entity.HasKey(x => x.SuggestionId);
        entity.Property(x => x.SuggestionId).ValueGeneratedNever();
        entity.Property(x => x.Text).HasMaxLength(1000).IsRequired();
        entity.Property(x => x.CreatedAtUtc).IsRequired();
        entity.HasIndex(x => new { x.IncidentId, x.CreatedAtUtc });
        entity.HasOne(x => x.Incident).WithMany()
            .HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.Author).WithMany()
            .HasForeignKey(x => x.AuthorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// Cierre anticipado del buzón (RF21): lo registra el SySO/Mantenimiento a cargo. Sin esta fila el buzón
/// cierra solo a las seis horas del cierre formal. No modifica la hora ni el autor del cierre del incidente.
/// </summary>
public sealed class SuggestionMailboxClosure
{
    public Guid IncidentId { get; set; }
    public DateTimeOffset ClosedAtUtc { get; set; }
    public Guid ClosedByUserId { get; set; }
}

public sealed class SuggestionMailboxClosureConfiguration : IEntityTypeConfiguration<SuggestionMailboxClosure>
{
    public void Configure(EntityTypeBuilder<SuggestionMailboxClosure> entity)
    {
        entity.ToTable("SuggestionMailboxClosures");
        entity.HasKey(x => x.IncidentId);
        entity.Property(x => x.IncidentId).ValueGeneratedNever();
        entity.HasOne<Incident>().WithOne().HasForeignKey<SuggestionMailboxClosure>(x => x.IncidentId)
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ClosedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
