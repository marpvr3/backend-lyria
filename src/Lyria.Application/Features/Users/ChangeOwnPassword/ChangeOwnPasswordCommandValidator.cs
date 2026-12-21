using FluentValidation;
using Lyria.Application.Features.MobileRegistrations.Register;

namespace Lyria.Application.Features.Users.ChangeOwnPassword;

/// <summary>
/// Validación de entrada del cambio de contraseña propio. La nueva contraseña cumple las mismas reglas que el
/// registro móvil; la actual solo se acota en longitud para no verificar entradas desmesuradas.
/// </summary>
public sealed class ChangeOwnPasswordCommandValidator : AbstractValidator<ChangeOwnPasswordCommand>
{
    public ChangeOwnPasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty()
            .WithMessage("La contraseña actual es obligatoria.")
            .MaximumLength(RegisterMobileUserCommandValidator.PasswordMaxLength)
            .WithMessage("La contraseña actual no es válida.");

        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .WithMessage("La nueva contraseña es obligatoria.")
            .MinimumLength(RegisterMobileUserCommandValidator.PasswordMinLength)
            .WithMessage($"La nueva contraseña debe tener al menos {RegisterMobileUserCommandValidator.PasswordMinLength} caracteres.")
            .MaximumLength(RegisterMobileUserCommandValidator.PasswordMaxLength)
            .WithMessage($"La nueva contraseña no puede superar los {RegisterMobileUserCommandValidator.PasswordMaxLength} caracteres.");
    }
}
