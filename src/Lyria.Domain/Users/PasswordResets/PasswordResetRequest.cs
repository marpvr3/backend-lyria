using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Users.PasswordResets;

/// <summary>
/// Solicitud de restablecimiento de contraseña de una cuenta (flujo anónimo de «olvidé mi contraseña»). La contraseña NO
/// cambia al crearla: solo cambia cuando quien la solicita demuestra, con el código enviado al correo verificado de la
/// cuenta, que lo controla. Solo se conserva el HMAC del código (ligado al propósito, al usuario, a esta solicitud y al
/// correo); el código en claro se entrega una única vez por correo.
/// </summary>
/// <remarks>
/// <see cref="SecurityVersion"/> es la versión de seguridad de la cuenta en el momento de la solicitud: cualquier evento que
/// invalide las sesiones (cambio de contraseña, suspensión, cambio de correo, otro restablecimiento) sube la versión y la
/// solicitud deja de ser canjeable, aunque no haya vencido. Como máximo hay UNA solicitud vigente por usuario (índice único
/// filtrado); una nueva solicitud revoca la anterior. La invalidación es lógica: la fila se conserva como historial y como
/// base de los límites persistidos (intervalo y tope por ventana), que no se eluden reenviando. La entidad no almacena el
/// código en claro, contraseñas, tokens ni correos.
/// </remarks>
public sealed class PasswordResetRequest : Entity<PasswordResetRequestId>
{
    /// <summary>Longitud exacta de un HMAC-SHA256 en hexadecimal.</summary>
    public const int CodeHashLength = 64;

    /// <summary>Intentos fallidos que invalidan una solicitud cuando no se indica otro valor.</summary>
    public const int DefaultMaximumFailedAttempts = 5;

    public UserId UserId { get; private set; }
    public string CodeHash { get; private set; } = null!;
    public int SecurityVersion { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? UsedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public int FailedAttempts { get; private set; }

    public bool IsUsed => UsedAtUtc is not null;

    public bool IsRevoked => RevokedAtUtc is not null;

    private PasswordResetRequest()
    {
    }

    private PasswordResetRequest(
        PasswordResetRequestId id,
        UserId userId,
        string codeHash,
        int securityVersion,
        DateTime createdAtUtc,
        DateTime expiresAtUtc)
        : base(id)
    {
        UserId = userId;
        CodeHash = codeHash;
        SecurityVersion = securityVersion;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public static PasswordResetRequest Create(
        PasswordResetRequestId id,
        UserId userId,
        string codeHash,
        int securityVersion,
        DateTime createdAtUtc,
        DateTime expiresAtUtc)
    {
        if (userId.Value == Guid.Empty)
        {
            throw new PasswordResetRequestException("El usuario de la solicitud de restablecimiento es obligatorio.");
        }

        string normalizedHash = NormalizeCodeHash(codeHash);

        if (normalizedHash.Length != CodeHashLength || !normalizedHash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            throw new PasswordResetRequestException(
                $"El hash del código debe ser hexadecimal de exactamente {CodeHashLength} caracteres.");
        }

        if (securityVersion < 0)
        {
            throw new PasswordResetRequestException("La versión de seguridad de la solicitud no puede ser negativa.");
        }

        if (expiresAtUtc <= createdAtUtc)
        {
            throw new PasswordResetRequestException(
                "La fecha de expiración de la solicitud debe ser posterior a su fecha de creación.");
        }

        return new PasswordResetRequest(id, userId, normalizedHash, securityVersion, createdAtUtc, expiresAtUtc);
    }

    public bool IsExpired(DateTime utcNow) => utcNow >= ExpiresAtUtc;

    public bool HasExceededMaximumAttempts(int maximumFailedAttempts = DefaultMaximumFailedAttempts)
    {
        if (maximumFailedAttempts <= 0)
        {
            throw new PasswordResetRequestException("El máximo de intentos fallidos debe ser mayor que cero.");
        }

        return FailedAttempts >= maximumFailedAttempts;
    }

    /// <summary>
    /// Canjeable: ni usada, ni revocada, ni vencida, ni con intentos agotados, y emitida bajo la versión de seguridad
    /// vigente de la cuenta.
    /// </summary>
    public bool IsRedeemable(DateTime utcNow, int currentSecurityVersion, int maximumFailedAttempts = DefaultMaximumFailedAttempts) =>
        !IsUsed
        && !IsRevoked
        && !IsExpired(utcNow)
        && !HasExceededMaximumAttempts(maximumFailedAttempts)
        && SecurityVersion == currentSecurityVersion;

    public void RegisterFailedAttempt()
    {
        if (IsUsed || IsRevoked)
        {
            throw new PasswordResetRequestException("No se pueden registrar intentos sobre una solicitud usada o revocada.");
        }

        FailedAttempts++;
    }

    public void MarkAsUsed(DateTime usedAtUtc)
    {
        if (IsUsed)
        {
            throw new PasswordResetRequestException("La solicitud de restablecimiento ya fue utilizada.");
        }

        if (IsRevoked)
        {
            throw new PasswordResetRequestException("No se puede utilizar una solicitud revocada.");
        }

        if (IsExpired(usedAtUtc))
        {
            throw new PasswordResetRequestException("No se puede utilizar una solicitud vencida.");
        }

        if (usedAtUtc < CreatedAtUtc)
        {
            throw new PasswordResetRequestException("La fecha de uso no puede ser anterior a la de creación.");
        }

        UsedAtUtc = usedAtUtc;
    }

    public void Revoke(DateTime revokedAtUtc)
    {
        if (IsRevoked)
        {
            throw new PasswordResetRequestException("La solicitud de restablecimiento ya está revocada.");
        }

        if (IsUsed)
        {
            throw new PasswordResetRequestException("No se puede revocar una solicitud ya utilizada.");
        }

        if (revokedAtUtc < CreatedAtUtc)
        {
            throw new PasswordResetRequestException("La fecha de revocación no puede ser anterior a la de creación.");
        }

        RevokedAtUtc = revokedAtUtc;
    }

    public static string NormalizeCodeHash(string codeHash) =>
        string.IsNullOrWhiteSpace(codeHash) ? string.Empty : codeHash.Trim().ToLowerInvariant();
}
