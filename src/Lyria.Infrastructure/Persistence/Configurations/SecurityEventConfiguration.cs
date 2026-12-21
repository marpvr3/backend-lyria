using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lyria.Infrastructure.Persistence.Configurations;

internal sealed class SecurityEventConfiguration
    : IEntityTypeConfiguration<SecurityEvent>
{
    public void Configure(EntityTypeBuilder<SecurityEvent> builder)
    {
        builder.ToTable("EventosSeguridad");

        builder.HasKey(e => e.Id)
            .HasName("PK_EventosSeguridad");

        builder.Property(e => e.Id)
            .HasColumnName("EventoSeguridadId")
            .HasConversion(
                id => id.Value,
                value => new SecurityEventId(value))
            .ValueGeneratedNever();

        builder.Property(e => e.OccurredAtUtc)
            .HasColumnName("FechaEvento")
            .HasColumnType("datetime2")
            .IsRequired();

        builder.Property(e => e.EventType)
            .HasColumnName("TipoEvento")
            .HasMaxLength(SecurityEvent.EventTypeMaxLength)
            .IsUnicode(false)
            .IsRequired();

        builder.Property(e => e.Outcome)
            .HasColumnName("Resultado")
            .HasMaxLength(9)
            .IsUnicode(false)
            .HasConversion(
                outcome => outcome.ToString(),
                value => Enum.Parse<SecurityEventOutcome>(value))
            .IsRequired();

        builder.Property(e => e.ActorUserId)
            .HasColumnName("ActorUsuarioId")
            .HasConversion(
                id => id == null ? (Guid?)null : id.Value.Value,
                value => value == null ? null : new UserId(value.Value))
            .IsRequired(false);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(e => e.ActorUserId)
            .HasConstraintName("FK_EventosSeguridad_Usuarios_ActorUsuarioId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => e.ActorUserId)
            .HasDatabaseName("IX_EventosSeguridad_ActorUsuarioId")
            .HasFilter("[ActorUsuarioId] IS NOT NULL");

        builder.Property(e => e.DatabaseOperator)
            .HasColumnName("OperadorBaseDatos")
            .HasMaxLength(SecurityEvent.DatabaseOperatorMaxLength)
            .IsRequired(false);

        builder.Property(e => e.ResourceType)
            .HasColumnName("RecursoTipo")
            .HasMaxLength(SecurityEvent.ResourceTypeMaxLength)
            .IsUnicode(false)
            .IsRequired(false);

        builder.Property(e => e.ResourceId)
            .HasColumnName("RecursoId")
            .IsRequired(false);

        builder.Property(e => e.Code)
            .HasColumnName("Codigo")
            .HasMaxLength(SecurityEvent.CodeMaxLength)
            .IsUnicode(false)
            .IsRequired(false);

        builder.Property(e => e.Detail)
            .HasColumnName("Detalle")
            .HasMaxLength(SecurityEvent.DetailMaxLength)
            .IsRequired(false);

        builder.Property(e => e.CorrelationId)
            .HasColumnName("CorrelacionId")
            .HasMaxLength(SecurityEvent.CorrelationIdMaxLength)
            .IsUnicode(false)
            .IsRequired(false);
    }
}
