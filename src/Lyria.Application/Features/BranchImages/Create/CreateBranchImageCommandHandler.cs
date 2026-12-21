using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common.Results;
using Lyria.Domain.Establishments.Branches;

namespace Lyria.Application.Features.BranchImages.Create;

public sealed class CreateBranchImageCommandHandler(
    IBranchImageRepository imageRepository,
    IEstablishmentBranchRepository branchRepository)
    : ICommandHandler<CreateBranchImageCommand, BranchImageId>
{
    public async ValueTask<Result<BranchImageId>> Handle(
        CreateBranchImageCommand command,
        CancellationToken cancellationToken)
    {
        var branchId = new EstablishmentBranchId(command.BranchId);

        bool branchExists = await branchRepository.ExistsByIdAsync(branchId, cancellationToken);

        if (!branchExists)
        {
            return Result.Failure<BranchImageId>(
                BranchImageErrors.BranchNotFound(command.BranchId));
        }

        // El registro por URL externa conserva su contrato: no limita la galería (no consume
        // almacenamiento propio) ni promueve una principal que no se pidió.
        Result<BranchImage> registered = await BranchImageRegistration.RegisterAsync(
            imageRepository,
            BranchImageId.New(),
            branchId,
            command.Url,
            command.FileName,
            command.AlternativeText,
            command.IsPrimary,
            command.SortOrder,
            storageKey: null,
            mimeType: null,
            maxActiveImages: null,
            promoteWhenNoPrimary: false,
            beforeSave: null,
            cancellationToken);

        return registered.IsFailure
            ? Result.Failure<BranchImageId>(registered.Error)
            : Result.Success(registered.Value.Id);
    }
}
