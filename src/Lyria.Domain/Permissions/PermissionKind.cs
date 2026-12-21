namespace Lyria.Domain.Permissions;

/// <summary>
/// Clasificación de un permiso del catálogo. Determina qué concesiones lo otorgan y si
/// puede almacenarse en un rol.
/// </summary>
public enum PermissionKind
{
    /// <summary>
    /// Se resuelve por identidad autenticada, cuenta activa y propiedad. No se almacena en
    /// un rol ni se otorga mediante una asignación.
    /// </summary>
    Base = 0,

    /// <summary>
    /// Privilegiado que exige una concesión de alcance Global; una asignación de
    /// establecimiento o sede no lo otorga.
    /// </summary>
    GlobalOnly = 1,

    /// <summary>
    /// Privilegiado que admite los alcances indicados en su definición.
    /// </summary>
    Scoped = 2
}
