using FluentValidation;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

public sealed class ConfirmOwnEmailChangeCommandValidator : AbstractValidator<ConfirmOwnEmailChangeCommand>
{
    /// <summary>Longitud exacta del código (la misma de la verificación de correo).</summary>
    public const int CodeLength = 6;

    public ConfirmOwnEmailChangeCommandValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty()
            .WithMessage("El código es obligatorio.")
            .Must(code => code is not null && code.Length == CodeLength && code.All(char.IsAsciiDigit))
            .WithMessage($"El código debe tener {CodeLength} dígitos.");
    }
}
