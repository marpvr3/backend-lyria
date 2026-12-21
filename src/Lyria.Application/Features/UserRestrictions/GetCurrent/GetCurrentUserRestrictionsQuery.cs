using Lyria.Application.Abstractions.Messaging;
using Lyria.Application.Common.Results;

namespace Lyria.Application.Features.UserRestrictions.GetCurrent;

/// <summary>
/// Restricciones del usuario autenticado.
/// </summary>
/// <remarks>
/// No lleva parámetros de forma deliberada: la identidad se resuelve exclusivamente
/// desde el access token validado, nunca desde datos enviados por el cliente.
/// </remarks>
public sealed record GetCurrentUserRestrictionsQuery
    : IQuery<Result<IReadOnlyList<CurrentUserRestrictionResponse>>>;
