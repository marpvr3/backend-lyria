using FluentValidation;
using Lyria.Application.Features.Users;
using Lyria.Domain.Users;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

public sealed class RequestOwnEmailChangeCommandValidator : AbstractValidator<RequestOwnEmailChangeCommand>
{
    public RequestOwnEmailChangeCommandValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty()
            .WithMessage("La contraseña actual es obligatoria.")
            .MaximumLength(128)
            .WithMessage("La contraseña actual no puede superar los 128 caracteres.");

        RuleFor(x => x.NewEmail)
            .NotEmpty()
            .WithMessage("El nuevo correo electrónico es obligatorio.")
            .MaximumLength(User.EmailMaxLength)
            .WithMessage($"El correo electrónico no puede superar los {User.EmailMaxLength} caracteres.")
            .EmailAddress()
            .WithMessage("El correo electrónico no tiene un formato válido.");
    }
}
