using FluentValidation;

namespace Lyria.Application.Features.Establishments.UploadLogo;

public sealed class UploadEstablishmentLogoCommandValidator
    : AbstractValidator<UploadEstablishmentLogoCommand>
{
    public UploadEstablishmentLogoCommandValidator()
    {
        RuleFor(x => x.Id)
            .NotEmpty().WithMessage("El identificador del establecimiento es obligatorio.");
    }
}
