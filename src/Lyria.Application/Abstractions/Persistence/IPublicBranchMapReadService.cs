using Lyria.Application.Common;
using Lyria.Application.Features.PublicCatalog;

namespace Lyria.Application.Abstractions.Persistence;

public interface IPublicBranchMapReadService
{
    Task<PagedResponse<PublicBranchMapItemResponse>> ListAsync(
        PublicBranchMapFilter filter,
        CancellationToken cancellationToken);
}
