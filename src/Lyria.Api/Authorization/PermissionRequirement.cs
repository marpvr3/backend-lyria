using Microsoft.AspNetCore.Authorization;

namespace Lyria.Api.Authorization;

/// <summary>
/// Requisito de autorización: el usuario autenticado debe poseer el permiso indicado. El nombre
/// de la política coincide con el código del permiso.
/// </summary>
/// <param name="PermissionCode">Código <c>area:accion</c> del catálogo de permisos.</param>
public sealed record PermissionRequirement(string PermissionCode) : IAuthorizationRequirement;
