namespace Lyria.Domain.SecurityEvents;

/// <summary>
/// Códigos estables de los eventos de seguridad. El resultado (éxito, denegación o fallo) se
/// registra aparte, de modo que un mismo tipo describe la operación en cualquiera de ellos.
/// </summary>
public static class SecurityEventTypes
{
    public const string RoleAssigned = "RoleAssigned";
    public const string AssignmentActivated = "AssignmentActivated";
    public const string AssignmentDeactivated = "AssignmentDeactivated";
    public const string AssignmentFinalized = "AssignmentFinalized";
    public const string RoleActivated = "RoleActivated";
    public const string RoleDeactivated = "RoleDeactivated";
    public const string UserStatusChanged = "UserStatusChanged";
    public const string RolePermissionAdded = "RolePermissionAdded";
    public const string RolePermissionRemoved = "RolePermissionRemoved";
    public const string AdminProvisioned = "AdminProvisioned";

    /// <summary>Se invalidaron las sesiones de una cuenta: sube la versión de seguridad y se revocan sus refresh tokens.</summary>
    public const string SessionsRevoked = "SessionsRevoked";

    /// <summary>La persona usuaria cambió su propia contraseña (exito) o presentó una contraseña actual incorrecta (denegacion).</summary>
    public const string PasswordChanged = "PasswordChanged";

    /// <summary>Solicitud de cambio de correo propio (éxito) o contraseña actual incorrecta (denegación).</summary>
    public const string EmailChangeRequested = "EmailChangeRequested";

    /// <summary>Confirmación del cambio de correo propio (éxito) o código incorrecto (denegación).</summary>
    public const string EmailChanged = "EmailChanged";

    /// <summary>Solicitud de restablecimiento de contraseña (éxito: se emitió un código a una cuenta elegible).</summary>
    public const string PasswordResetRequested = "PasswordResetRequested";

    /// <summary>Restablecimiento de contraseña (éxito) o código incorrecto sobre una solicitud aplicable (denegación).</summary>
    public const string PasswordReset = "PasswordReset";

    /// <summary>Denegación del Gate o del Behavior de autorización.</summary>
    /// <summary>Una persona usuaria cargó una imagen en la galería de una sede (éxito).</summary>
    public const string ImageUploaded = "ImageUploaded";

    /// <summary>Una persona usuaria reemplazó el logotipo de un establecimiento por un archivo (éxito).</summary>
    public const string LogoUploaded = "LogoUploaded";

    public const string AccessDenied = "AccessDenied";

    /// <summary>Fallo de infraestructura al evaluar la autorización.</summary>
    public const string AuthorizationEvaluationFailed = "AuthorizationEvaluationFailed";

    public static IReadOnlyList<string> All { get; } =
    [
        RoleAssigned,
        AssignmentActivated,
        AssignmentDeactivated,
        AssignmentFinalized,
        RoleActivated,
        RoleDeactivated,
        UserStatusChanged,
        RolePermissionAdded,
        RolePermissionRemoved,
        AdminProvisioned,
        SessionsRevoked,
        PasswordChanged,
        EmailChangeRequested,
        EmailChanged,
        PasswordResetRequested,
        PasswordReset,
        ImageUploaded,
        LogoUploaded,
        AccessDenied,
        AuthorizationEvaluationFailed
    ];
}
