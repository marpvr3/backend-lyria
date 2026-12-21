namespace Lyria.Application.Abstractions.Notifications;

/// <summary>
/// Envío de correo electrónico transaccional.
/// </summary>
/// <remarks>
/// La abstracción es independiente del proveedor: no expone tipos SMTP, direcciones de
/// servidor, credenciales ni plantillas. La composición del mensaje y la conexión con el
/// proveedor viven íntegramente en Infrastructure.
///
/// El envío nunca ocurre dentro de una transacción de base de datos: los casos de uso
/// confirman primero y envían después.
/// </remarks>
public interface IEmailSender
{
    /// <summary>
    /// Envía al usuario el código con el que confirma su correo electrónico.
    /// </summary>
    /// <param name="recipientEmail">
    /// Correo del usuario. Es el único destino admitido del código.
    /// </param>
    /// <param name="recipientName">Nombre del usuario, para el saludo del mensaje.</param>
    /// <param name="verificationCode">
    /// Código de seis dígitos en claro. No debe registrarse en logs ni devolverse por la API.
    /// </param>
    /// <param name="expiresAtUtc">Instante en el que el código deja de ser válido.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task SendEmailVerificationCodeAsync(
        string recipientEmail,
        string recipientName,
        string verificationCode,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Envía el código del cambio de correo al NUEVO correo (es el único destino admitido: demuestra que la persona lo
    /// controla). El correo actual de la cuenta no cambia hasta que se confirme.
    /// </summary>
    /// <param name="newEmail">Nuevo correo, normalizado.</param>
    /// <param name="recipientName">Nombre de la persona, para el saludo.</param>
    /// <param name="code">Código de seis dígitos en claro. No debe registrarse en logs ni devolverse por la API.</param>
    /// <param name="expiresAtUtc">Instante en el que el código deja de ser válido.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task SendEmailChangeCodeAsync(
        string newEmail,
        string recipientName,
        string code,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Avisa al correo ANTERIOR de que el correo de la cuenta cambió. Se envía después de confirmar la transacción y su
    /// fallo no revierte nada. No incluye códigos: solo el nuevo correo enmascarado.
    /// </summary>
    /// <param name="previousEmail">Correo anterior de la cuenta.</param>
    /// <param name="recipientName">Nombre de la persona, para el saludo.</param>
    /// <param name="maskedNewEmail">Nuevo correo parcialmente oculto.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task SendEmailChangedNoticeAsync(
        string previousEmail,
        string recipientName,
        string maskedNewEmail,
        CancellationToken cancellationToken);

    /// <summary>
    /// Avisa al correo ANTERIOR de que se SOLICITÓ cambiar el correo de la cuenta (aún no confirmado). No incluye el código
    /// ni el nuevo correo completo, solo el enmascarado: es informativo, no exige ninguna acción para continuar.
    /// </summary>
    /// <param name="currentEmail">Correo actual de la cuenta (el que sigue vigente hasta confirmar).</param>
    /// <param name="recipientName">Nombre de la persona, para el saludo.</param>
    /// <param name="maskedNewEmail">Nuevo correo solicitado, parcialmente oculto.</param>
    /// <param name="expiresAtUtc">Instante en el que la solicitud deja de ser válida.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task SendEmailChangeRequestedNoticeAsync(
        string currentEmail,
        string recipientName,
        string maskedNewEmail,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Envía el código de restablecimiento de contraseña al correo VERIFICADO de la cuenta (único destino admitido).
    /// </summary>
    /// <param name="recipientEmail">Correo verificado de la cuenta.</param>
    /// <param name="recipientName">Nombre de la persona, para el saludo.</param>
    /// <param name="code">Código de seis dígitos en claro. No debe registrarse en logs ni devolverse por la API.</param>
    /// <param name="expiresAtUtc">Instante en el que el código deja de ser válido.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task SendPasswordResetCodeAsync(
        string recipientEmail,
        string recipientName,
        string code,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Avisa a la cuenta de que su contraseña fue restablecida y de que sus sesiones se cerraron. Se envía después de
    /// confirmar la transacción y su fallo no revierte nada. Nunca incluye contraseñas ni códigos.
    /// </summary>
    /// <param name="recipientEmail">Correo de la cuenta.</param>
    /// <param name="recipientName">Nombre de la persona, para el saludo.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task SendPasswordResetNoticeAsync(
        string recipientEmail,
        string recipientName,
        CancellationToken cancellationToken);
}
