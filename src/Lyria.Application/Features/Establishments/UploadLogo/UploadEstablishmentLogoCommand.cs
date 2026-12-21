using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.Establishments.UploadLogo;

/// <summary>
/// Reemplaza el logotipo de un establecimiento por un archivo de imagen.
/// </summary>
/// <remarks>
/// Lo puede ejecutar cualquier persona autenticada con cuenta activa: la decisión la toma el <c>Gate</c>
/// (permiso base <c>media:upload-images</c>), por lo que el mensaje no declara requisitos de acceso. Cada
/// reemplazo queda registrado con la persona que lo hizo.
/// </remarks>
/// <param name="Id">Identificador del establecimiento.</param>
/// <param name="Content">Contenido del archivo. El comando no lo conserva ni lo cierra.</param>
/// <param name="OriginalFileName">Nombre que informa el cliente; solo se usa para comprobar la extensión.</param>
public sealed record UploadEstablishmentLogoCommand(
    Guid Id,
    Stream? Content,
    string? OriginalFileName) : ICommand<EstablishmentLogoResponse>;

/// <summary>Logotipo vigente del establecimiento.</summary>
/// <param name="LogoUrl">URL pública del logotipo.</param>
public sealed record EstablishmentLogoResponse(string LogoUrl);
