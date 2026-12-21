using FluentValidation;
using Lyria.Domain.Users;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>
/// Validación de entrada de la solicitud. Solo comprueba la forma del correo: un valor mal formado no puede corresponder a
/// ninguna cuenta, de modo que rechazarlo aquí no revela nada sobre su existencia.
/// </summary>
public sealed class RequestPasswordResetCommandValidator : AbstractValidator<RequestPasswordResetCommand>
{
    public RequestPasswordResetCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .WithMessage("El correo electrónico es obligatorio.")
            .MaximumLength(User.EmailMaxLength)
            .WithMessage($"El correo electrónico no puede superar los {User.EmailMaxLength} caracteres.")
            .EmailAddress()
            .WithMessage("El correo electrónico no tiene un formato válido.");
    }
}
