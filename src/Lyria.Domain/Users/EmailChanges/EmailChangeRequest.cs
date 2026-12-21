using Lyria.Domain.Abstractions;

namespace Lyria.Domain.Users.EmailChanges;

/// <summary>
/// Solicitud de cambio de correo de una persona autenticada. El correo de la cuenta NO cambia al crearla: solo cambia
/// cuando la persona demuestra, con el código enviado al NUEVO correo, que lo controla. Solo se conserva el HMAC del
/// código (ligado al usuario y al correo nuevo); el código en claro se entrega una única vez por correo.
/// </summary>
/// <remarks>
/// <see cref="SecurityVersion"/> es la versión de seguridad de la cuenta que autorizó la solicitud: cualquier evento
/// que invalide las sesiones (cambio de contraseña, suspensión, otro cambio de correo) sube la versión de la cuenta y la
/// solicitud deja de ser canjeable, aunque no haya vencido. Como máximo hay UNA solicitud vigente por usuario (índice
/// único filtrado); una nueva solicitud revoca la anterior. La invalidación es lógica: la fila se conserva como
/// historial y como base de los límites persistidos (intervalo y tope diario), que no se eluden reenviando.
/// La entidad no almacena el código en claro, contraseñas, tokens ni el correo anterior.
/// </remarks>
public sealed class EmailChangeRequest : Entity<EmailChangeRequestId>
{
    /// <summary>Longitud exacta de un HMAC-SHA256 en hexadecimal.</summary>
    public const int CodeHashLength = 64;

    /// <summary>Intentos fallidos que invalidan una solicitud cuando no se indica otro valor.</summary>
    public const int DefaultMaximumFailedAttempts = 5;

    public UserId UserId { get; private set; }
    public string NewEmail { get; private set; } = null!;
    public string CodeHash { get; private set; } = null!;
    public int SecurityVersion { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? UsedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public int FailedAttempts { get; private set; }

    public bool IsUsed => UsedAtUtc is not null;

    public bool IsRevoked => RevokedAtUtc is not null;

    private EmailChangeRequest()
    {
    }

    private EmailChangeRequest(
        EmailChangeRequestId id,
        UserId userId,
        string newEmail,
        string codeHash,
        int securityVersion,
        DateTime createdAtUtc,
        DateTime expiresAtUtc)
        : base(id)
    {
        UserId = userId;
        NewEmail = newEmail;
        CodeHash = codeHash;
        SecurityVersion = securityVersion;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public static EmailChangeRequest Create(
        EmailChangeRequestId id,
        UserId userId,
        string newEmail,
        string codeHash,
        int securityVersion,
        DateTime createdAtUtc,
        DateTime expiresAtUtc)
    {
        if (userId.Value == Guid.Empty)
        {
            throw new EmailChangeRequestException("El usuario de la solicitud de cambio de correo es obligatorio.");
        }

        string normalizedEmail = User.NormalizeEmail(newEmail);

        if (string.IsNullOrEmpty(normalizedEmail) || normalizedEmail.Length > User.EmailMaxLength)
        {
            throw new EmailChangeRequestException("El nuevo correo de la solicitud no es válido.");
        }

        string normalizedHash = NormalizeCodeHash(codeHash);

        if (normalizedHash.Length != CodeHashLength || !normalizedHash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            throw new EmailChangeRequestException(
                $"El hash del código debe ser hexadecimal de exactamente {CodeHashLength} caracteres.");
        }

        if (securityVersion < 0)
        {
            throw new EmailChangeRequestException("La versión de seguridad de la solicitud no puede ser negativa.");
        }

        if (expiresAtUtc <= createdAtUtc)
        {
            throw new EmailChangeRequestException(
                "La fecha de expiración de la solicitud debe ser posterior a su fecha de creación.");
        }

        return new EmailChangeRequest(id, userId, normalizedEmail, normalizedHash, securityVersion, createdAtUtc, expiresAtUtc);
    }

    public bool IsExpired(DateTime utcNow) => utcNow >= ExpiresAtUtc;

    public bool HasExceededMaximumAttempts(int maximumFailedAttempts = DefaultMaximumFailedAttempts)
    {
        if (maximumFailedAttempts <= 0)
        {
            throw new EmailChangeRequestException("El máximo de intentos fallidos debe ser mayor que cero.");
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
            throw new EmailChangeRequestException("No se pueden registrar intentos sobre una solicitud usada o revocada.");
        }

        FailedAttempts++;
    }

    public void MarkAsUsed(DateTime usedAtUtc)
    {
        if (IsUsed)
        {
            throw new EmailChangeRequestException("La solicitud de cambio de correo ya fue utilizada.");
        }

        if (IsRevoked)
        {
            throw new EmailChangeRequestException("No se puede utilizar una solicitud revocada.");
        }

        if (IsExpired(usedAtUtc))
        {
            throw new EmailChangeRequestException("No se puede utilizar una solicitud vencida.");
        }

        if (usedAtUtc < CreatedAtUtc)
        {
            throw new EmailChangeRequestException("La fecha de uso no puede ser anterior a la de creación.");
        }

        UsedAtUtc = usedAtUtc;
    }

    public void Revoke(DateTime revokedAtUtc)
    {
        if (IsRevoked)
        {
            throw new EmailChangeRequestException("La solicitud de cambio de correo ya está revocada.");
        }

        if (IsUsed)
        {
            throw new EmailChangeRequestException("No se puede revocar una solicitud ya utilizada.");
        }

        if (revokedAtUtc < CreatedAtUtc)
        {
            throw new EmailChangeRequestException("La fecha de revocación no puede ser anterior a la de creación.");
        }

        RevokedAtUtc = revokedAtUtc;
    }

    public static string NormalizeCodeHash(string codeHash) =>
        string.IsNullOrWhiteSpace(codeHash) ? string.Empty : codeHash.Trim().ToLowerInvariant();
}
