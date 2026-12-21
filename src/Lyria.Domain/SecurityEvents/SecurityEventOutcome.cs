namespace Lyria.Domain.SecurityEvents;

/// <summary>
/// Resultado de una operación registrada en el log de seguridad.
/// </summary>
public enum SecurityEventOutcome
{
    /// <summary>La operación se ejecutó.</summary>
    Succeeded = 0,

    /// <summary>Una comprobación de autorización rechazó la operación de un actor autenticado.</summary>
    Denied = 1,

    /// <summary>Un fallo de infraestructura impidió evaluar o ejecutar la operación.</summary>
    Failed = 2
}
