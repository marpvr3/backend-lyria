namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Cómo se interpretó el claim <c>sv</c> (versión de seguridad) del access token de la solicitud.
/// </summary>
public enum SecurityVersionClaimKind
{
    /// <summary>El token trae exactamente un <c>sv</c> válido (entero no negativo, sin ceros a la izquierda).</summary>
    Version = 0,

    /// <summary>
    /// El token no trae <c>sv</c> y se emitió antes de incorporarlo: se interpreta como versión 0 SOLO dentro de la
    /// ventana de compatibilidad documentada (<see cref="SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc"/>).
    /// </summary>
    LegacyAbsent = 1,

    /// <summary>
    /// Claim malformado, negativo, desbordado o duplicado, o ausente fuera de la ventana de compatibilidad: no
    /// coincide con ninguna versión.
    /// </summary>
    Rejected = 2
}

/// <summary>
/// Versión de seguridad que acredita el access token de la solicitud. Nunca se devuelve al cliente.
/// </summary>
public readonly record struct SecurityVersionClaim(SecurityVersionClaimKind Kind, int Value)
{
    public static SecurityVersionClaim ForVersion(int value) => new(SecurityVersionClaimKind.Version, value);

    public static SecurityVersionClaim LegacyAbsent { get; } = new(SecurityVersionClaimKind.LegacyAbsent, 0);

    public static SecurityVersionClaim Rejected { get; } = new(SecurityVersionClaimKind.Rejected, 0);

    /// <summary>
    /// Versión que el token acredita para condicionar una escritura: la del claim, 0 para un token anterior a
    /// <c>sv</c> dentro de la ventana, y <c>null</c> si el claim fue rechazado.
    /// </summary>
    public int? AcceptedVersion => Kind switch
    {
        SecurityVersionClaimKind.Version => Value,
        SecurityVersionClaimKind.LegacyAbsent => 0,
        _ => null
    };

    /// <summary>
    /// Indica si el token acredita la versión vigente de la cuenta. Un token sin <c>sv</c> equivale a la versión 0:
    /// si la cuenta ya avanzó de versión, se rechaza.
    /// </summary>
    public bool Accepts(int currentVersion) => Kind switch
    {
        SecurityVersionClaimKind.Version => Value == currentVersion,
        SecurityVersionClaimKind.LegacyAbsent => currentVersion == 0,
        _ => false
    };
}

/// <summary>
/// Reglas de interpretación del claim <c>sv</c>.
/// </summary>
public static class SecurityVersionPolicy
{
    /// <summary>Nombre del claim.</summary>
    public const string ClaimName = "sv";

    /// <summary>
    /// Fin de la ventana de compatibilidad con access tokens emitidos ANTES de incorporar <c>sv</c>. Un access token
    /// dura <c>Jwt:AccessTokenMinutes</c> (15 minutos), así que los tokens sin <c>sv</c> desaparecen solos poco después
    /// del despliegue; la fecha deja un margen amplio y es un límite DURO: pasada, un token sin <c>sv</c> se rechaza
    /// aunque el código siga presente. Después se elimina <see cref="SecurityVersionClaimKind.LegacyAbsent"/> en una
    /// versión posterior (ver account-security-design.md).
    /// </summary>
    public static readonly DateTime LegacyTokenCompatibilityEndsAtUtc =
        new(2027, 1, 14, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Interpreta los valores del claim <c>sv</c> presentes en el token. Exactamente uno, entero no negativo en
    /// notación decimal canónica; ausente, solo dentro de la ventana de compatibilidad.
    /// </summary>
    public static SecurityVersionClaim Interpret(IReadOnlyList<string> values, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (values.Count == 0)
        {
            return utcNow < LegacyTokenCompatibilityEndsAtUtc
                ? SecurityVersionClaim.LegacyAbsent
                : SecurityVersionClaim.Rejected;
        }

        if (values.Count > 1)
        {
            return SecurityVersionClaim.Rejected;
        }

        string raw = values[0];

        bool canonical = raw.Length > 0
                         && raw.All(char.IsAsciiDigit)
                         && (raw.Length == 1 || raw[0] != '0');

        return canonical && int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int version)
            ? SecurityVersionClaim.ForVersion(version)
            : SecurityVersionClaim.Rejected;
    }
}
