using FluentValidation;
using Lyria.Application.Features.MobileRegistrations.Register;
using Lyria.Domain.Users;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Validación de entrada de la confirmación. El correo y el código solo se acotan en forma (un valor con otra forma no puede
/// corresponder a ningún código emitido); la nueva contraseña cumple las mismas reglas que el registro móvil y el cambio de
/// contraseña propio. Ninguna regla depende del estado de la cuenta.
/// </summary>
public sealed class ConfirmPasswordResetCommandValidator : AbstractValidator<ConfirmPasswordResetCommand>
{
    /// <summary>Longitud exacta del código (la misma de la verificación de correo).</summary>
    public const int CodeLength = 6;

    public ConfirmPasswordResetCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .WithMessage("El correo electrónico es obligatorio.")
            .MaximumLength(User.EmailMaxLength)
            .WithMessage($"El correo electrónico no puede superar los {User.EmailMaxLength} caracteres.");

        RuleFor(x => x.Code)
            .NotEmpty()
            .WithMessage("El código es obligatorio.")
            .Must(code => code is not null && code.Length == CodeLength && code.All(char.IsAsciiDigit))
            .WithMessage($"El código debe tener {CodeLength} dígitos.");

        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .WithMessage("La nueva contraseña es obligatoria.")
            .MinimumLength(RegisterMobileUserCommandValidator.PasswordMinLength)
            .WithMessage($"La nueva contraseña debe tener al menos {RegisterMobileUserCommandValidator.PasswordMinLength} caracteres.")
            .MaximumLength(RegisterMobileUserCommandValidator.PasswordMaxLength)
            .WithMessage($"La nueva contraseña no puede superar los {RegisterMobileUserCommandValidator.PasswordMaxLength} caracteres.");
    }
}
