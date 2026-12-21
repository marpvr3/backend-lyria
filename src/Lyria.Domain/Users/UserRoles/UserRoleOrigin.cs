namespace Lyria.Domain.Users.UserRoles;

/// <summary>
/// Canal por el que se creó una asignación de rol. Una asignación sin origen (<c>null</c>)
/// es histórica: su origen no es verificable y no se atribuye a ningún canal.
/// </summary>
public enum UserRoleOrigin
{
    /// <summary>Asignada automáticamente por el registro móvil.</summary>
    Registration = 0,

    /// <summary>
    /// Asignada mediante la API de administración. Indica el canal, no la identidad: mientras los
    /// endpoints administrativos no exijan autenticación, <c>GrantedByUserId</c> es <c>null</c> y
    /// no significa que un administrador autenticado haya otorgado la asignación.
    /// </summary>
    Administrative = 1,

    /// <summary>Asignada mediante el procedimiento operativo de aprovisionamiento.</summary>
    Provisioning = 2
}
