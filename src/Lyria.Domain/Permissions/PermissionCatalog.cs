using Lyria.Domain.Users.UserRoles;

namespace Lyria.Domain.Permissions;

/// <summary>
/// Catálogo cerrado de permisos de Lyria. Se define en código y se siembra únicamente
/// mediante migraciones controladas; no se sincroniza al arrancar ni se amplía en tiempo
/// de ejecución.
/// </summary>
public static class PermissionCatalog
{
    /// <summary>
    /// Fecha de creación fija con la que se siembran los permisos del catálogo.
    /// </summary>
    public static readonly DateTime SeededAtUtc =
        new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private static readonly ScopeType[] GlobalOnlyScopes = [ScopeType.Global];

    private static readonly ScopeType[] EstablishmentScopes =
        [ScopeType.Establishment, ScopeType.Global];

    private static readonly ScopeType[] BranchScopes =
        [ScopeType.Branch, ScopeType.Establishment, ScopeType.Global];

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        GlobalOnly(PermissionCodes.AdminManageUsers, "5638b65a-12a0-42cc-84b7-5e4100104ede"),
        GlobalOnly(PermissionCodes.AdminManageRoles, "de1c2da7-682e-449f-8bb1-546bb9d3241f"),
        GlobalOnly(PermissionCodes.AdminAssignRoles, "063a4ba4-9e4d-4b3f-805a-0c6b1bfb8a02"),
        GlobalOnly(PermissionCodes.AdminManageCatalogs, "dd7d4a13-4220-4312-acfe-212e53f5b9af"),
        GlobalOnly(PermissionCodes.EstablishmentsCreate, "795d2635-22e5-4f0f-b4d3-1b5dc7c0d676"),
        GlobalOnly(PermissionCodes.EstablishmentsChangeStatus, "af45dabb-b1ad-48a8-8715-b36d4112e997"),
        GlobalOnly(PermissionCodes.BranchesChangeStatus, "5938f385-2ceb-4483-8ac3-3c7f73c5df1f"),
        Scoped(PermissionCodes.EstablishmentsUpdate, "e384c53e-5e90-4764-aa39-dff90f8ddf89", EstablishmentScopes),
        Scoped(PermissionCodes.BranchesCreate, "4622c164-0c48-4902-82df-872f914694df", EstablishmentScopes),
        Scoped(PermissionCodes.BranchesUpdate, "33f09cc1-35da-412a-934b-5484b3bded79", BranchScopes),
        Scoped(PermissionCodes.BranchesManageHours, "10b6f981-a697-44a8-954b-a73fd58ae1ea", BranchScopes),
        Scoped(PermissionCodes.BranchesManageServices, "0954eb56-68d6-4b99-a8fc-dabde280c86e", BranchScopes),
        Scoped(PermissionCodes.BranchesManageImages, "ed588566-6d49-42a0-bb4d-9ee773b5c9ba", BranchScopes),
        Scoped(PermissionCodes.BranchesManageDietary, "dc385140-83a5-4a91-82ee-3c4bd92bd82d", BranchScopes),
        Base(PermissionCodes.ProfilesReadOwn),
        Base(PermissionCodes.ProfilesUpdateOwn),
        Base(PermissionCodes.ProfilesManageDietaryNeeds),
        Base(PermissionCodes.MediaUploadImages)
    ];

    /// <summary>
    /// Permisos que se almacenan en la base de datos y pueden asociarse a un rol. Excluye los
    /// permisos base.
    /// </summary>
    public static IReadOnlyList<PermissionDefinition> Stored { get; } =
        [.. All.Where(definition => definition.IsStored)];

    public static PermissionDefinition? Find(string? code) =>
        All.FirstOrDefault(definition => definition.Code == code);

    public static bool Contains(string? code) => Find(code) is not null;

    private static PermissionDefinition GlobalOnly(string code, string id) =>
        new(code, PermissionKind.GlobalOnly, new PermissionId(Guid.Parse(id)), GlobalOnlyScopes);

    private static PermissionDefinition Scoped(
        string code,
        string id,
        ScopeType[] allowedScopes) =>
        new(code, PermissionKind.Scoped, new PermissionId(Guid.Parse(id)), allowedScopes);

    private static PermissionDefinition Base(string code) =>
        new(code, PermissionKind.Base, null, []);
}
