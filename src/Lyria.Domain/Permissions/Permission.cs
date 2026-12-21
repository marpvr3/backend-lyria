using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Entidad de referencia del catálogo de permisos. Tiene un código único <c>area:accion</c>
/// y no se crea ni se modifica en tiempo de ejecución: el catálogo se siembra mediante
/// migraciones controladas.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Permission is the name of the authorization domain concept, not a code-access permission")]
public sealed partial class Permission : Entity<PermissionId>, IAuditableEntity
{
    public const int CodeMaxLength = 100;

    public string Code { get; private set; } = null!;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public void SetCreatedAtUtc(DateTime value) => CreatedAtUtc = value;
    public void SetUpdatedAtUtc(DateTime value) => UpdatedAtUtc = value;

    private Permission()
    {
    }

    private Permission(PermissionId id, string code)
        : base(id)
    {
        Code = code;
    }

    public static Permission Create(PermissionId id, string code)
    {
        if (id.Value == Guid.Empty)
        {
            throw new PermissionException("El identificador del permiso es obligatorio.");
        }

        string normalizedCode = NormalizeCode(code);
        ValidateCode(normalizedCode);

        return new Permission(id, normalizedCode);
    }

    public static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        return code.Trim();
    }

    private static void ValidateCode(string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            throw new PermissionException("El código del permiso es obligatorio.");
        }

        if (code.Length > CodeMaxLength)
        {
            throw new PermissionException(
                $"El código del permiso no puede superar los {CodeMaxLength} caracteres.");
        }

        if (!CodeFormatRegex().IsMatch(code))
        {
            throw new PermissionException(
                "El código del permiso debe tener el formato 'area:accion', " +
                "en minúsculas y con guiones.");
        }
    }

    [GeneratedRegex("^[a-z]+(-[a-z]+)*:[a-z]+(-[a-z]+)*$")]
    private static partial Regex CodeFormatRegex();
}
