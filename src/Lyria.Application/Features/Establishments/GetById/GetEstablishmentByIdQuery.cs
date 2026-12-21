using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.Establishments.GetById;

public sealed record GetEstablishmentByIdQuery(Guid Id)
    : IQuery<Result<EstablishmentResponse>>,
    IAuthorizedRequest
{
    public IReadOnlyList<AccessRequirement> AccessRequirements =>
        AdministrativeAccess.Contained;
}
