using Lyria.Application.Common.Errors;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Errores del restablecimiento de contraseña. Existe un único error de confirmación, deliberadamente genérico: un correo
/// inexistente, una cuenta no activa o sin correo verificado, una solicitud inexistente, vencida, usada, revocada, agotada o
/// emitida bajo otra versión de seguridad, y un código incorrecto son indistinguibles entre sí.
/// </summary>
public static class PasswordResetErrors
{
    public static Error InvalidCode() =>
        Error.Validation(
            "PasswordReset.InvalidCode",
            "El código no es válido o ya no está vigente.");
}
