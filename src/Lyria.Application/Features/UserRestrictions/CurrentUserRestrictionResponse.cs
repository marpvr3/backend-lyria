namespace Lyria.Application.Features.UserRestrictions;

/// <summary>
/// Restricción asociada al usuario autenticado, para la aplicación móvil.
/// </summary>
/// <remarks>
/// Contiene únicamente lo que consume la aplicación móvil: no incluye el identificador del
/// usuario, el nivel de importancia ni fechas de auditoría.
/// </remarks>
/// <param name="Name">Nombre completo del usuario (nombre y apellido).</param>
/// <param name="RestrictionName">Nombre de la restricción.</param>
/// <param name="RestrictionId">Identificador de la restricción.</param>
public sealed record CurrentUserRestrictionResponse(
    string Name,
    string RestrictionName,
    Guid RestrictionId);
