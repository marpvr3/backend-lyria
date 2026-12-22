using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.PublicCatalog.GetBranchesMap;

public sealed class GetPublicBranchesMapQueryHandler(
    IPublicBranchMapReadService readService,
    TimeProvider timeProvider)
    : IQueryHandler<GetPublicBranchesMapQuery, Result<PagedResponse<PublicBranchMapItemResponse>>>
{
    public async ValueTask<Result<PagedResponse<PublicBranchMapItemResponse>>> Handle(
        GetPublicBranchesMapQuery query,
        CancellationToken cancellationToken)
    {
        var filter = new PublicBranchMapFilter(
            string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim(),
            query.CategoryId,
            string.IsNullOrWhiteSpace(query.City) ? null : query.City.Trim(),
            query.RestrictionIds ?? [],
            !string.Equals(query.RestrictionMatch?.Trim(), GetPublicBranchesMapQueryValidator.MatchAny,
                StringComparison.OrdinalIgnoreCase),
            query.ComplianceLevel,
            query.IsCertified,
            query.OpenNow,
            query.Lat,
            query.Lng,
            query.RadiusKm,
            query.MinLat,
            query.MinLng,
            query.MaxLat,
            query.MaxLng,
            query.Page,
            query.PageSize,
            timeProvider.GetUtcNow());

        var result = await readService.ListAsync(filter, cancellationToken);

        return Result.Success(result);
    }
}
