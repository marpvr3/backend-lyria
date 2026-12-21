namespace Lyria.Domain.Permissions;

/// <summary>
/// Códigos estables del catálogo de permisos, con formato <c>area:accion</c>. Un código
/// nunca se renombra.
/// </summary>
public static class PermissionCodes
{
    public const string AdminManageUsers = "admin:manage-users";
    public const string AdminManageRoles = "admin:manage-roles";
    public const string AdminAssignRoles = "admin:assign-roles";
    public const string AdminManageCatalogs = "admin:manage-catalogs";

    public const string EstablishmentsCreate = "establishments:create";
    public const string EstablishmentsChangeStatus = "establishments:change-status";
    public const string EstablishmentsUpdate = "establishments:update";

    public const string BranchesCreate = "branches:create";
    public const string BranchesUpdate = "branches:update";
    public const string BranchesChangeStatus = "branches:change-status";
    public const string BranchesManageHours = "branches:manage-hours";
    public const string BranchesManageServices = "branches:manage-services";
    public const string BranchesManageImages = "branches:manage-images";
    public const string BranchesManageDietary = "branches:manage-dietary";

    public const string ProfilesReadOwn = "profiles:read-own";
    public const string ProfilesUpdateOwn = "profiles:update-own";
    public const string ProfilesManageDietaryNeeds = "profiles:manage-dietary-needs";

    /// <summary>
    /// Permiso base: cualquier persona autenticada, con cuenta activa (y por tanto con correo verificado) puede
    /// cargar imágenes. No otorga ninguna capacidad de gestión sobre las imágenes existentes.
    /// </summary>
    public const string MediaUploadImages = "media:upload-images";
}
