using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Registra eventos de seguridad que no deben perderse con el rollback de la operación
/// principal (denegaciones y fallos), mediante una conexión y una transacción independientes.
/// </summary>
/// <remarks>
/// Es de mejor esfuerzo y nunca lanza: si el registro falla, el fallo se anota en los logs
/// estructurados con el mismo contenido (sin datos sensibles) y no altera el resultado de la
/// operación ni concede acceso. Los eventos de operaciones exitosas no usan este contrato: se
/// escriben dentro de la transacción de la operación.
/// </remarks>
public interface ISecurityEventRecorder
{
    Task RecordAsync(SecurityEventDraft draft, CancellationToken cancellationToken);
}
