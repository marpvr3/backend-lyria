namespace Lyria.Application.Abstractions.Security;

public enum AuthorizationTargetKind
{
    /// <summary>Operación que no pertenece a un establecimiento ni a una sede.</summary>
    Global = 0,

    /// <summary>Recurso de un establecimiento.</summary>
    Establishment = 1,

    /// <summary>Recurso de una sede.</summary>
    Branch = 2,

    /// <summary>Recurso propiedad de un usuario; se resuelve por identidad y propiedad.</summary>
    Owner = 3
}
