namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Resultado de evaluar la autorización de una operación. Un fallo de infraestructura no es un
/// resultado: se propaga como excepción y la operación protegida no se ejecuta.
/// </summary>
public enum AuthorizationOutcome
{
    /// <summary>La operación está autorizada.</summary>
    Allowed = 0,

    /// <summary>
    /// No hay una identidad válida y activa: no hay usuario autenticado, o su cuenta ya no está
    /// activa. Se traduce a 401.
    /// </summary>
    Unauthenticated = 1,

    /// <summary>
    /// El usuario está autenticado pero no posee el permiso, la propiedad o el alcance
    /// suficiente. Se traduce a 403.
    /// </summary>
    Denied = 2
}
