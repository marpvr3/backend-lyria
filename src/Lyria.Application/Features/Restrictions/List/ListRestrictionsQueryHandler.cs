using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common;
using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Features.Restrictions.List;

/// <summary>
/// Lista el catálogo de restricciones. El registro de la aplicación lo consume antes de que el usuario
/// se autentique, por lo que la lectura sigue siendo pública, pero el servidor limita los datos
/// públicos: quien no posee <c>admin:manage-catalogs</c> con alcance Global solo recibe restricciones
/// activas, sea cual sea el valor de <c>isActive</c> que envíe. Pedir las inactivas devuelve una
/// página vacía; nunca las inactivas ni la información de su estado.
/// </summary>
public sealed class ListRestrictionsQueryHandler(
    IRestrictionReadService readService,
    IPermissionEvaluator evaluator)
    : IQueryHandler<ListRestrictionsQuery, PagedResponse<RestrictionListItemResponse>>
{
    public async ValueTask<PagedResponse<RestrictionListItemResponse>> Handle(
        ListRestrictionsQuery query,
        CancellationToken cancellationToken)
    {
        bool isCatalogAdministrator = await IsCatalogAdministratorAsync(cancellationToken);

        bool? isActive = query.IsActive;

        if (!isCatalogAdministrator)
        {
            if (query.IsActive == false)
            {
                return new PagedResponse<RestrictionListItemResponse>([], query.Page, query.PageSize, 0);
            }

            isActive = true;
        }

        var filter = new RestrictionListFilter(
            query.Search, isActive, query.Page, query.PageSize);

        return await readService.ListAsync(filter, cancellationToken);
    }

    private async Task<bool> IsCatalogAdministratorAsync(CancellationToken cancellationToken)
    {
        try
        {
            AuthorizationOutcome outcome = await evaluator.EvaluateAsync(
                AdministrativeAccess.ManageCatalogs[0], cancellationToken);

            return outcome == AuthorizationOutcome.Allowed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Falla cerrada: ante cualquier fallo se ofrece solo la vista pública.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
