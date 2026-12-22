using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Common;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.PublicCatalog.GetBranchesMap;

public sealed record GetPublicBranchesMapQuery(
    string? Search,
    Guid? CategoryId,
    string? City,
    IReadOnlyList<Guid>? RestrictionIds,
    string? RestrictionMatch,
    int? ComplianceLevel,
    bool? IsCertified,
    bool? OpenNow,
    decimal? Lat,
    decimal? Lng,
    double? RadiusKm,
    decimal? MinLat,
    decimal? MinLng,
    decimal? MaxLat,
    decimal? MaxLng,
    int Page = 1,
    int PageSize = 20)
    : IQuery<Result<PagedResponse<PublicBranchMapItemResponse>>>;
