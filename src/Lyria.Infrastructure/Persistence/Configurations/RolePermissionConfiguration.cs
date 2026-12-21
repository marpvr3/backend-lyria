using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Roles.RolePermissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lyria.Infrastructure.Persistence.Configurations;

internal sealed class RolePermissionConfiguration
    : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("RolPermisos");

        builder.HasKey(rp => new { rp.RoleId, rp.PermissionId })
            .HasName("PK_RolPermisos");

        builder.Property(rp => rp.RoleId)
            .HasColumnName("RolId")
            .HasConversion(
                id => id.Value,
                value => new RoleId(value));

        builder.Property(rp => rp.PermissionId)
            .HasColumnName("PermisoId")
            .HasConversion(
                id => id.Value,
                value => new PermissionId(value));

        builder.HasOne<Role>()
            .WithMany()
            .HasForeignKey(rp => rp.RoleId)
            .HasConstraintName("FK_RolPermisos_Roles_RolId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Permission>()
            .WithMany()
            .HasForeignKey(rp => rp.PermissionId)
            .HasConstraintName("FK_RolPermisos_Permisos_PermisoId")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(rp => rp.PermissionId)
            .HasDatabaseName("IX_RolPermisos_PermisoId");

        builder.Property(rp => rp.CreatedAtUtc)
            .HasColumnName("FechaCreacion")
            .HasColumnType("datetime2")
            .IsRequired();
    }
}
