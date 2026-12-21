using FluentValidation;
using Lyria.Domain.Establishments.Branches;

namespace Lyria.Application.Features.BranchImages.Upload;

public sealed class UploadBranchImageCommandValidator
    : AbstractValidator<UploadBranchImageCommand>
{
    public UploadBranchImageCommandValidator()
    {
        RuleFor(x => x.BranchId)
            .NotEmpty().WithMessage("El identificador de la sede es obligatorio.");

        RuleFor(x => x.AlternativeText)
            .MaximumLength(BranchImage.AlternativeTextMaxLength)
            .WithMessage($"El texto alternativo no puede superar los {BranchImage.AlternativeTextMaxLength} caracteres.")
            .When(x => x.AlternativeText is not null);

        RuleFor(x => x.SortOrder)
            .GreaterThanOrEqualTo(0)
            .WithMessage("El orden no puede ser negativo.")
            .When(x => x.SortOrder is not null);
    }
}
