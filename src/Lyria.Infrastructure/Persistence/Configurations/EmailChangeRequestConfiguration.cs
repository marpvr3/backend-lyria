using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lyria.Infrastructure.Persistence.Configurations;

internal sealed class EmailChangeRequestConfiguration : IEntityTypeConfiguration<EmailChangeRequest>
{
    public void Configure(EntityTypeBuilder<EmailChangeRequest> builder)
    {
        builder.ToTable(
            "CambiosCorreo",
            table =>
            {
                table.HasCheckConstraint("CK_CambiosCorreo_IntentosFallidos", "[IntentosFallidos] >= 0");
                table.HasCheckConstraint("CK_CambiosCorreo_VersionCuentaSolicitud", "[VersionCuentaSolicitud] >= 0");
            });

        builder.HasKey(r => r.Id)
            .HasName("PK_CambiosCorreo");

        builder.Property(r => r.Id)
            .HasColumnName("CambioCorreoId")
            .HasConversion(id => id.Value, value => new EmailChangeRequestId(value))
            .ValueGeneratedNever();

        builder.Property(r => r.UserId)
            .HasColumnName("UsuarioId")
            .HasConversion(id => id.Value, value => new UserId(value))
            .IsRequired();

        // Sin borrado en cascada: el historial de solicitudes no se pierde en silencio con el usuario.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .HasConstraintName("FK_CambiosCorreo_Usuarios_UsuarioId")
            .OnDelete(DeleteBehavior.Restrict);

        // Normalizado (minúsculas). Es el correo PROPUESTO: no se aplica a Usuarios.Email hasta confirmar.
        builder.Property(r => r.NewEmail)
            .HasColumnName("NuevoCorreo")
            .HasMaxLength(User.EmailMaxLength)
            .IsRequired();

        // Solo el HMAC-SHA256 en hexadecimal, ligado al usuario y al nuevo correo. El código nunca se persiste.
        builder.Property(r => r.CodeHash)
            .HasColumnName("CodigoHash")
            .HasMaxLength(EmailChangeRequest.CodeHashLength)
            .IsUnicode(false)
            .IsRequired();

        // Versión de seguridad de la cuenta que autorizó la solicitud: si la versión avanza, la solicitud deja de servir.
        builder.Property(r => r.SecurityVersion)
            .HasColumnName("VersionCuentaSolicitud")
            .IsRequired();

        builder.Property(r => r.CreatedAtUtc)
            .HasColumnName("FechaCreacion")
            .HasColumnType("datetime2")
            .IsRequired();

        builder.Property(r => r.ExpiresAtUtc)
            .HasColumnName("FechaExpiracion")
            .HasColumnType("datetime2")
            .IsRequired();

        builder.Property(r => r.UsedAtUtc)
            .HasColumnName("FechaUso")
            .HasColumnType("datetime2")
            .IsRequired(false);

        builder.Property(r => r.RevokedAtUtc)
            .HasColumnName("FechaRevocacion")
            .HasColumnType("datetime2")
            .IsRequired(false);

        builder.Property(r => r.FailedAttempts)
            .HasColumnName("IntentosFallidos")
            .IsRequired();

        // Como máximo UNA solicitud vigente por usuario: impide solicitudes incompatibles simultáneas y respalda a la
        // transacción (que ya serializa por la fila del usuario). Mismo patrón que UX_UsuarioRoles_Vigente.
        builder.HasIndex(r => r.UserId)
            .IsUnique()
            .HasDatabaseName("UX_CambiosCorreo_UsuarioId_Vigente")
            .HasFilter("[FechaUso] IS NULL AND [FechaRevocacion] IS NULL");

        // Respalda el intervalo mínimo y el tope por ventana (última creación y conteo por usuario, de cualquier estado).
        builder.HasIndex(r => new { r.UserId, r.CreatedAtUtc })
            .HasDatabaseName("IX_CambiosCorreo_UsuarioId_FechaCreacion");
    }
}
