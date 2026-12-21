namespace Lyria.Application.Abstractions.Security;

/// <summary>
/// Mensaje (comando o consulta) cuya ejecución requiere autorización. El pipeline la verifica
/// antes de ejecutar el manejador; los mensajes que no implementan esta interfaz no se ven
/// afectados.
/// </summary>
public interface IAuthorizedRequest
{
    /// <summary>
    /// Permisos que habilitan la operación. Basta con satisfacer cualquiera de ellos (por
    /// ejemplo, un permiso sobre el recurso propio o uno administrativo). Una lista vacía no
    /// autoriza nada.
    /// </summary>
    IReadOnlyList<AccessRequirement> AccessRequirements { get; }
}
