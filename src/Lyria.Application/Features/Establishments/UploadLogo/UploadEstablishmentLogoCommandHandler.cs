using System.Globalization;
using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Application.Features.Media;
using Lyria.Domain.Establishments;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Features.Establishments.UploadLogo;

public sealed class UploadEstablishmentLogoCommandHandler(
    IEstablishmentRepository repository,
    IImageStorage storage,
    ImageUploadValidator validator,
    ICurrentUser currentUser,
    IPermissionEvaluator permissions,
    ISecurityEventStager events,
    ILogger<UploadEstablishmentLogoCommandHandler> logger)
    : ICommandHandler<UploadEstablishmentLogoCommand, EstablishmentLogoResponse>
{
    public async ValueTask<Result<EstablishmentLogoResponse>> Handle(
        UploadEstablishmentLogoCommand command,
        CancellationToken cancellationToken)
    {
        // Defensa en profundidad: el Gate ya lo exigió, pero este manejador no depende de que se haya ejecutado. El
        // permiso base solo pide identidad válida y cuenta activa (incluida la versión de seguridad vigente).
        AuthorizationOutcome access = await permissions.EvaluateAccessAsync(
            PermissionCodes.MediaUploadImages, cancellationToken);

        if (access != AuthorizationOutcome.Allowed || currentUser.UserId is not { } actor)
        {
            return Result.Failure<EstablishmentLogoResponse>(access == AuthorizationOutcome.Denied
                ? AuthorizationErrors.Forbidden()
                : AuthenticationErrors.NotAuthenticated());
        }

        var id = new EstablishmentId(command.Id);

        Establishment? establishment = await repository.GetByIdAsync(id, cancellationToken);

        if (establishment is null)
        {
            return Result.Failure<EstablishmentLogoResponse>(
                EstablishmentErrors.NotFound(command.Id));
        }

        Result<ValidatedImage> validation = await validator.ValidateAsync(
            command.Content, command.OriginalFileName, cancellationToken);

        if (validation.IsFailure)
        {
            return Result.Failure<EstablishmentLogoResponse>(validation.Error);
        }

        ValidatedImage image = validation.Value;

        StoredImage stored;

        try
        {
            // Cada logo se guarda con un nombre nuevo: la URL cambia al reemplazarlo, de modo que
            // ninguna caché sirve el logo anterior, y el archivo previo no se sobrescribe.
            stored = await storage.SaveAsync(
                $"establishments/{id.Value:D}/logo",
                Guid.NewGuid(),
                image.Extension,
                image.Content,
                cancellationToken);
        }
        catch (ImageStorageException exception)
        {
            ImageUploadLog.StorageFailed(logger, exception);
            return Result.Failure<EstablishmentLogoResponse>(ImageUploadErrors.StorageUnavailable());
        }

        try
        {
            establishment.ReplaceLogo(stored.PublicUrl, stored.StorageKey);

            // La auditoría se guarda en la misma transacción que el cambio de logotipo.
            events.Stage(SecurityEventDraft.Create(
                SecurityEventTypes.LogoUploaded,
                SecurityEventOutcome.Succeeded,
                actor,
                resourceType: "Establishment",
                resourceId: id.Value,
                code: "Establishment.LogoUploaded",
                detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"format={image.Extension.TrimStart('.')};bytes={image.Content.Length}")));

            await repository.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await DiscardAsync(stored);
            throw;
        }

        ImageUploadLog.LogoUploaded(logger, actor.Value, id.Value);

        return Result.Success(new EstablishmentLogoResponse(stored.PublicUrl));
    }

    private async Task DiscardAsync(StoredImage stored)
    {
        try
        {
            await storage.DeleteAsync(stored.StorageKey, CancellationToken.None);
        }
        catch (ImageStorageException exception)
        {
            ImageUploadLog.DiscardFailed(logger, exception, stored.StorageKey);
        }
    }
}
