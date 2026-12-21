using Lyria.Application.Common.Errors;

namespace Lyria.Application.Common.Authorization;

public static class AuthorizationErrors
{
    /// <summary>
    /// El usuario está autenticado pero no tiene permiso, propiedad o alcance suficiente.
    /// </summary>
    public static Error Forbidden() =>
        Error.Forbidden(
            "Authorization.Forbidden",
            "No tiene permiso para realizar esta operación.");

    /// <summary>El actor intentó asignarse, activar o reactivar roles propios.</summary>
    public static Error SelfAssignment() =>
        Error.Forbidden(
            "Authorization.SelfAssignment",
            "No puede asignarse ni activar sus propios roles.");

    /// <summary>El actor intentó modificar o reactivar un rol que posee.</summary>
    public static Error SelfRoleModification() =>
        Error.Forbidden(
            "Authorization.SelfRoleModification",
            "No puede ampliar los permisos de un rol que posee.");

    /// <summary>El actor no posee algún permiso con cobertura del alcance destino.</summary>
    public static Error PrivilegeEscalation() =>
        Error.Forbidden(
            "Authorization.PrivilegeEscalation",
            "No puede otorgar permisos que no posee en el alcance indicado.");

    /// <summary>El permiso no pertenece al catálogo.</summary>
    public static Error UnknownPermission() =>
        Error.Forbidden(
            "Authorization.UnknownPermission",
            "El permiso indicado no es válido.");

    /// <summary>El rol predeterminado del registro móvil no puede contener permisos privilegiados.</summary>
    public static Error MobileRoleProtected() =>
        Error.Forbidden(
            "Authorization.MobileRoleProtected",
            "El rol predeterminado del registro móvil no puede conceder permisos privilegiados.");

    /// <summary>La operación dejaría al sistema sin administrador efectivo.</summary>
    public static Error LastAdministrator() =>
        Error.Conflict(
            "Authorization.LastAdministrator",
            "La operación dejaría al sistema sin un administrador efectivo.");

    /// <summary>No se obtuvo el bloqueo de coordinación en el tiempo previsto.</summary>
    public static Error OperationBusy() =>
        Error.Conflict(
            "Authorization.OperationBusy",
            "La operación está ocupada. Intente nuevamente en unos instantes.");

    /// <summary>
    /// Un fallo impidió evaluar la autorización. No revela detalles internos.
    /// </summary>
    public static Error EvaluationFailed() =>
        Error.Failure(
            "Authorization.EvaluationFailed",
            "No fue posible evaluar la autorización.");
}
