using Lyria.Domain.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lyria.Infrastructure.Persistence.Configurations;

internal sealed class PermissionConfiguration
    : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> builder)
    {
        builder.ToTable("Permisos");

        builder.HasKey(p => p.Id)
            .HasName("PK_Permisos");

        builder.Property(p => p.Id)
            .HasColumnName("PermisoId")
            .HasConversion(
                id => id.Value,
                value => new PermissionId(value))
            .ValueGeneratedNever();

        builder.Property(p => p.Code)
            .HasColumnName("Codigo")
            .HasMaxLength(Permission.CodeMaxLength)
            .IsUnicode(false)
            .IsRequired();

        builder.HasIndex(p => p.Code)
            .IsUnique()
            .HasDatabaseName("UX_Permisos_Codigo");

        builder.Property(p => p.CreatedAtUtc)
            .HasColumnName("FechaCreacion")
            .HasColumnType("datetime2")
            .IsRequired();

        builder.Property(p => p.UpdatedAtUtc)
            .HasColumnName("FechaActualizacion")
            .HasColumnType("datetime2")
            .IsRequired(false);

        // El catálogo se siembra únicamente mediante migraciones controladas. Los permisos
        // base se resuelven por identidad y propiedad, no se almacenan y no pueden asociarse
        // a un rol.
        builder.HasData(PermissionCatalog.Stored.Select(definition => new
        {
            Id = definition.Id!.Value,
            definition.Code,
            CreatedAtUtc = PermissionCatalog.SeededAtUtc
        }));
    }
}
