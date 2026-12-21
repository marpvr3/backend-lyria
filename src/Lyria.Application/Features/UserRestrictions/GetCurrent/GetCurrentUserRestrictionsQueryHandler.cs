using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;

namespace Lyria.Application.Features.UserRestrictions.GetCurrent;

/// <summary>
/// Devuelve las restricciones del usuario autenticado.
/// </summary>
/// <remarks>
/// Sin identidad válida se responde con el mismo error de autenticación que
/// <c>GET /users/me</c>. Una cuenta suspendida, eliminada, sin verificar o inexistente recibe
/// el mismo 401 (la decisión de «cuenta activa» la toma el motor de autorización, no la consulta de lectura).
/// </remarks>
public sealed class GetCurrentUserRestrictionsQueryHandler(
    ICurrentUser currentUser,
    IPermissionEvaluator evaluator,
    IUserRestrictionReadService readService)
    : IQueryHandler<
        GetCurrentUserRestrictionsQuery,
        Result<IReadOnlyList<CurrentUserRestrictionResponse>>>
{
    public async ValueTask<Result<IReadOnlyList<CurrentUserRestrictionResponse>>> Handle(
        GetCurrentUserRestrictionsQuery query,
        CancellationToken cancellationToken)
    {
        UserId? userId = currentUser.UserId;

        if (userId is null)
        {
            return Result.Failure<IReadOnlyList<CurrentUserRestrictionResponse>>(
                AuthenticationErrors.NotAuthenticated());
        }

        // Una cuenta no activa recibe 401 (no una lista vacia): la decision la toma el motor de autorizacion.
        AuthorizationOutcome outcome = await evaluator.EvaluateAsync(
            new AccessRequirement(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(userId.Value)),
            cancellationToken);

        if (outcome != AuthorizationOutcome.Allowed)
        {
            return Result.Failure<IReadOnlyList<CurrentUserRestrictionResponse>>(
                AuthenticationErrors.NotAuthenticated());
        }

        IReadOnlyList<CurrentUserRestrictionResponse> restrictions =
            await readService.ListByActiveUserAsync(userId.Value, cancellationToken);

        return Result.Success(restrictions);
    }
}
