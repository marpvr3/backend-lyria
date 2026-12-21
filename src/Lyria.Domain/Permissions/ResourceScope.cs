using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Users.UserRoles;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Alcance del recurso sobre el que se ejerce un permiso.
/// </summary>
public sealed record ResourceScope
{
    private ResourceScope(
        ScopeType type,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId)
    {
        Type = type;
        EstablishmentId = establishmentId;
        BranchId = branchId;
    }

    public ScopeType Type { get; }

    /// <summary>
    /// Establecimiento del recurso. Para una sede es su establecimiento; es
    /// <see langword="null"/> si no pudo determinarse.
    /// </summary>
    public EstablishmentId? EstablishmentId { get; }

    public EstablishmentBranchId? BranchId { get; }

    /// <summary>Recurso que no pertenece a un establecimiento ni a una sede.</summary>
    public static ResourceScope Global { get; } = new(ScopeType.Global, null, null);

    public static ResourceScope ForEstablishment(EstablishmentId establishmentId) =>
        new(ScopeType.Establishment, establishmentId, null);

    /// <summary>
    /// Recurso de una sede. Si su establecimiento no pudo determinarse (por ejemplo, la sede
    /// no existe), <paramref name="establishmentId"/> es <see langword="null"/> y solo una
    /// concesión Global lo cubre.
    /// </summary>
    public static ResourceScope ForBranch(
        EstablishmentBranchId branchId,
        EstablishmentId? establishmentId) =>
        new(ScopeType.Branch, establishmentId, branchId);
}
