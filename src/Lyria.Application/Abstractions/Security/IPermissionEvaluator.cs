namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Evalúa los permisos efectivos del usuario autenticado. Las concesiones se leen una sola vez
/// por solicitud y se reutilizan dentro de ella; no se conservan entre solicitudes.
/// </summary>
/// <remarks>
/// Un fallo de infraestructura se propaga como excepción: nunca se traduce en una autorización
/// exitosa.
/// </remarks>
public interface IPermissionEvaluator
{
    /// <summary>
    /// Comprobación previa: el usuario posee el permiso en algún alcance válido para él. No
    /// verifica un recurso concreto, de modo que un permiso con alcance también debe verificarse
    /// con <see cref="EvaluateAsync"/>.
    /// </summary>
    ValueTask<AuthorizationOutcome> EvaluateAccessAsync(
        string permissionCode,
        CancellationToken cancellationToken);

    /// <summary>
    /// Verifica el permiso sobre el recurso concreto, incluidos el alcance y la propiedad.
    /// </summary>
    ValueTask<AuthorizationOutcome> EvaluateAsync(
        AccessRequirement required,
        CancellationToken cancellationToken);
}
