namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Permiso que exige una operación y recurso sobre el que se ejerce.
/// </summary>
/// <param name="PermissionCode">Código <c>area:accion</c> del catálogo de permisos.</param>
/// <param name="Target">Recurso objetivo.</param>
public sealed record AccessRequirement(string PermissionCode, AuthorizationTarget Target);
