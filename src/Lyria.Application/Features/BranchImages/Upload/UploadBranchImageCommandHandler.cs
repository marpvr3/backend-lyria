using System.Globalization;
using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Application.Features.Media;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.BranchImages.Upload;

public sealed class UploadBranchImageCommandHandler(
    IBranchImageRepository imageRepository,
    IEstablishmentBranchRepository branchRepository,
    IImageStorage storage,
    ImageUploadValidator validator,
    IImageUploadPolicy policy,
    ICurrentUser currentUser,
    IPermissionEvaluator permissions,
    ISecurityEventStager events,
    ILogger<UploadBranchImageCommandHandler> logger)
    : ICommandHandler<UploadBranchImageCommand, BranchImageResponse>
{
    public async ValueTask<Result<BranchImageResponse>> Handle(
        UploadBranchImageCommand command,
        CancellationToken cancellationToken)
    {
        // Defensa en profundidad: el Gate ya lo exigió, pero este manejador no depende de que se haya ejecutado. El
        // permiso base solo pide identidad válida y cuenta activa (incluida la versión de seguridad vigente).
        AuthorizationOutcome access = await permissions.EvaluateAccessAsync(
            PermissionCodes.MediaUploadImages, cancellationToken);

        if (access != AuthorizationOutcome.Allowed || currentUser.UserId is not { } actor)
        {
            return Result.Failure<BranchImageResponse>(access == AuthorizationOutcome.Denied
                ? AuthorizationErrors.Forbidden()
                : AuthenticationErrors.NotAuthenticated());
        }

        var branchId = new EstablishmentBranchId(command.BranchId);

        bool branchExists = await branchRepository.ExistsByIdAsync(branchId, cancellationToken);

        if (!branchExists)
        {
            return Result.Failure<BranchImageResponse>(
                BranchImageErrors.BranchNotFound(command.BranchId));
        }

        Result<ValidatedImage> validation = await validator.ValidateAsync(
            command.Content, command.OriginalFileName, cancellationToken);

        if (validation.IsFailure)
        {
            return Result.Failure<BranchImageResponse>(validation.Error);
        }

        // Cualquier persona activa puede aportar una imagen, pero decidir cuál es la principal y en qué orden
        // se muestran es gestionar la galería: queda reservado a quien tiene branches:manage-images en la sede.
        bool canManage = await permissions.EvaluateAsync(
            new AccessRequirement(
                PermissionCodes.BranchesManageImages,
                AuthorizationTarget.ForBranch(branchId)),
            cancellationToken) == AuthorizationOutcome.Allowed;

        ValidatedImage image = validation.Value;
        var imageId = BranchImageId.New();

        StoredImage stored;

        try
        {
            stored = await storage.SaveAsync(
                $"branches/{branchId.Value:D}",
                imageId.Value,
                image.Extension,
                image.Content,
                cancellationToken);
        }
        catch (ImageStorageException exception)
        {
            ImageUploadLog.StorageFailed(logger, exception);
            return Result.Failure<BranchImageResponse>(ImageUploadErrors.StorageUnavailable());
        }

        // A partir de aquí el archivo ya existe en el almacenamiento: si el registro no se confirma,
        // se retira para que no quede publicado sin una imagen que lo referencie.
        try
        {
            // La auditoría (beforeSave) se guarda en la misma transacción que la imagen.
            Result<BranchImage> registered = await BranchImageRegistration.RegisterAsync(
                imageRepository,
                imageId,
                branchId,
                stored.PublicUrl,
                image.FileName,
                command.AlternativeText,
                isPrimary: canManage && command.IsPrimary,
                sortOrder: canManage ? command.SortOrder : null,
                stored.StorageKey,
                image.MimeType,
                policy.MaxActiveImagesPerBranch,
                promoteWhenNoPrimary: canManage,
                beforeSave: saved => events.Stage(SecurityEventDraft.Create(
                    SecurityEventTypes.ImageUploaded,
                    SecurityEventOutcome.Succeeded,
                    actor,
                    resourceType: "BranchImage",
                    resourceId: saved.Id.Value,
                    code: "BranchImage.Uploaded",
                    detail: string.Create(
                        CultureInfo.InvariantCulture,
                        $"branch={branchId.Value:D};format={image.Extension.TrimStart('.')};bytes={image.Content.Length}"))),
                cancellationToken);

            if (registered.IsFailure)
            {
                await DiscardAsync(stored);
                return Result.Failure<BranchImageResponse>(registered.Error);
            }

            BranchImage saved = registered.Value;
            ImageUploadLog.ImageUploaded(logger, actor.Value, saved.Id.Value, branchId.Value);

            return Result.Success(new BranchImageResponse(
                saved.Id.Value,
                saved.Url,
                saved.FileName,
                saved.AlternativeText,
                saved.IsPrimary,
                saved.SortOrder,
                saved.IsActive));
        }
        catch
        {
            await DiscardAsync(stored);
            throw;
        }
    }

    private async Task DiscardAsync(StoredImage stored)
    {
        try
        {
            // No se propaga la cancelación de la solicitud: el retiro debe completarse.
            await storage.DeleteAsync(stored.StorageKey, CancellationToken.None);
        }
        catch (ImageStorageException exception)
        {
            ImageUploadLog.DiscardFailed(logger, exception, stored.StorageKey);
        }
    }
}
