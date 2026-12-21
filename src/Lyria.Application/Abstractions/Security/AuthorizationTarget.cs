using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Users;

namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Recurso concreto sobre el que un mensaje solicita ejercer un permiso. Lo declara el propio
/// mensaje, a partir de sus identificadores; nunca se infiere del cliente ni del nombre de un rol.
/// </summary>
public sealed record AuthorizationTarget
{
    private AuthorizationTarget(
        AuthorizationTargetKind kind,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId,
        UserId? ownerId)
    {
        Kind = kind;
        EstablishmentId = establishmentId;
        BranchId = branchId;
        OwnerId = ownerId;
    }

    public AuthorizationTargetKind Kind { get; }

    public EstablishmentId? EstablishmentId { get; }

    public EstablishmentBranchId? BranchId { get; }

    public UserId? OwnerId { get; }

    public static AuthorizationTarget Global { get; } =
        new(AuthorizationTargetKind.Global, null, null, null);

    public static AuthorizationTarget ForEstablishment(EstablishmentId establishmentId) =>
        new(AuthorizationTargetKind.Establishment, establishmentId, null, null);

    /// <summary>
    /// Recurso de una sede. El establecimiento al que pertenece se resuelve al evaluar, una sola
    /// vez por solicitud.
    /// </summary>
    public static AuthorizationTarget ForBranch(EstablishmentBranchId branchId) =>
        new(AuthorizationTargetKind.Branch, null, branchId, null);

    public static AuthorizationTarget ForOwner(UserId ownerId) =>
        new(AuthorizationTargetKind.Owner, null, null, ownerId);
}
