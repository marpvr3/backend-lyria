using Lyria.Application.Common.Errors;

namespace Lyria.Application.Features.Users;

public static class UserErrors
{
    public static Error NotFound(Guid id) =>
        Error.NotFound(
            "Users.NotFound",
            $"No se encontró el usuario con ID '{id}'.");

    public static Error EmailAlreadyExists() =>
        Error.Conflict(
            "Users.EmailAlreadyExists",
            "Ya existe un usuario con ese correo electrónico.");

    public static Error InvalidEmail() =>
        Error.Validation(
            "Users.InvalidEmail",
            "El correo electrónico no tiene un formato válido.");

    public static Error CurrentPasswordIncorrect() =>
        Error.Validation(
            "Users.CurrentPasswordIncorrect",
            "La contraseña actual no es correcta.");

    public static Error NewPasswordMustDiffer() =>
        Error.Validation(
            "Users.NewPasswordMustDiffer",
            "La nueva contraseña debe ser distinta de la actual.");

    public static Error PasswordChangeConflict() =>
        Error.Conflict(
            "Users.PasswordChangeConflict",
            "La cuenta cambió mientras se procesaba la solicitud. Inténtalo de nuevo.");

    public static Error NewEmailMustDiffer() =>
        Error.Validation(
            "Users.NewEmailMustDiffer",
            "El nuevo correo debe ser distinto del actual.");

    public static Error EmailChangeCodeInvalid() =>
        Error.Validation(
            "Users.EmailChangeCodeInvalid",
            "El código no es válido o ya no está vigente.");

    public static Error EmailChangeConflict() =>
        Error.Conflict(
            "Users.EmailChangeConflict",
            "La cuenta cambió mientras se procesaba la solicitud. Inténtalo de nuevo.");

    public static Error EmailChangeTooManyRequests() =>
        Error.TooManyRequests(
            "Users.EmailChangeTooManyRequests",
            "Se alcanzó el límite de solicitudes de cambio de correo. Inténtalo más tarde.");

    public static Error EmailChangeDeliveryFailed() =>
        Error.Unavailable(
            "Users.EmailChangeDeliveryFailed",
            "No se pudo enviar el código al nuevo correo. Solicita el cambio de nuevo en unos minutos.");

    public static Error InvalidStatus() =>
        Error.Validation(
            "Users.InvalidStatus",
            "El estado proporcionado no es válido.");
}
