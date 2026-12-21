using Lyria.Application.Common.Authorization;

namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Prepara un evento de seguridad de una operación EXITOSA para que se guarde en la misma transacción que
/// los cambios del caso de uso: o se guardan juntos o no se guarda ninguno.
/// </summary>
/// <remarks>
/// A diferencia de <see cref="ISecurityEventRecorder"/> (denegaciones y fallos, con una conexión independiente
/// para que sobrevivan a un rollback), aquí el evento solo debe existir si la operación existió. No escribe nada
/// por sí mismo: el evento se persiste con el siguiente guardado del repositorio del caso de uso.
/// </remarks>
public interface ISecurityEventStager
{
    void Stage(SecurityEventDraft draft);
}
