namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Respuesta de la solicitud de restablecimiento. Es idéntica en todos los casos: correo inexistente, cuenta suspendida,
/// eliminada o sin verificar, límites persistidos alcanzados, fallo de envío y envío efectivo. No revela si la cuenta
/// existe ni en qué estado está, y nunca contiene el código.
/// </summary>
/// <param name="Message">Mensaje genérico para la persona usuaria.</param>
public sealed record PasswordResetRequestedResponse(string Message)
{
    public const string GenericMessage =
        "Si existe una cuenta con ese correo, se enviará un código para restablecer la contraseña.";

    public static PasswordResetRequestedResponse Generic() => new(GenericMessage);
}
