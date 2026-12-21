namespace Lyria.Application.Abstractions.Persistence;

/// <summary>
/// El registro móvil no puede completarse con seguridad: el rol que se asignaría contiene
/// permisos privilegiados, o no pudo obtenerse el bloqueo de coordinación. La transacción se
/// revierte y no se crea nada. No transporta datos del rol ni de la configuración.
/// </summary>
public sealed class MobileRegistrationUnavailableException : Exception
{
    public MobileRegistrationUnavailableException()
        : base("El registro móvil no está disponible.")
    {
    }

    public MobileRegistrationUnavailableException(string message)
        : base(message)
    {
    }

    public MobileRegistrationUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
