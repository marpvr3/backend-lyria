using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.BranchImages.Upload;

/// <summary>
/// Carga un archivo de imagen para la galería de una sede.
/// </summary>
/// <remarks>
/// Lo puede ejecutar cualquier persona autenticada con cuenta activa: la decisión la toma el <c>Gate</c>
/// (permiso base <c>media:upload-images</c>), porque no hay un recurso con dueño que comprobar. Por eso el
/// mensaje no declara requisitos de acceso. Lo que solo puede hacer quien administra la sede
/// (<c>branches:manage-images</c> con cobertura de la sede) —fijar la imagen principal y elegir el orden— se
/// resuelve en el manejador.
/// </remarks>
/// <param name="BranchId">Identificador de la sede.</param>
/// <param name="Content">Contenido del archivo. El comando no lo conserva ni lo cierra.</param>
/// <param name="OriginalFileName">Nombre que informa el cliente; solo se usa para mostrar y comprobar la extensión.</param>
/// <param name="AlternativeText">Texto alternativo de la imagen.</param>
/// <param name="IsPrimary">Solicita que sea la imagen principal; solo lo respeta quien administra la sede.</param>
/// <param name="SortOrder">Posición en la galería; solo la respeta quien administra la sede, el resto se agrega al final.</param>
public sealed record UploadBranchImageCommand(
    Guid BranchId,
    Stream? Content,
    string? OriginalFileName,
    string? AlternativeText,
    bool IsPrimary,
    int? SortOrder) : ICommand<BranchImageResponse>;
