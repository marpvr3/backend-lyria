namespace Lyria.Application.Features.PublicCatalog;

/// <summary>
/// Sede lista para dibujarse como marca en el mapa público.
/// </summary>
/// <param name="BranchId">Identificador de la sede.</param>
/// <param name="Name">Nombre de la sede.</param>
/// <param name="Establishment">Establecimiento al que pertenece.</param>
/// <param name="Location">Coordenadas de la sede (siempre presentes y válidas).</param>
/// <param name="Address">Dirección de la sede.</param>
/// <param name="PrimaryImage">
/// Imagen principal activa; si la sede no tiene ninguna marcada como principal, su primera
/// imagen activa por orden (con <c>IsPrimary = false</c>). Nulo si no tiene imágenes activas.
/// </param>
/// <param name="Restrictions">Restricciones alimentarias activas de la sede.</param>
/// <param name="Availability">Disponibilidad en el instante de la consulta.</param>
/// <param name="DistanceKm">Distancia en kilómetros al punto de referencia; nulo si no se envió lat y lng.</param>
public sealed record PublicBranchMapItemResponse(
    Guid BranchId,
    string Name,
    PublicBranchMapEstablishmentResponse Establishment,
    PublicBranchLocationResponse Location,
    PublicBranchAddressResponse Address,
    PublicBranchImageResponse? PrimaryImage,
    IReadOnlyList<PublicBranchRestrictionResponse> Restrictions,
    PublicBranchAvailabilityResponse Availability,
    double? DistanceKm);

/// <summary>
/// Establecimiento resumido de una sede del mapa.
/// </summary>
public sealed record PublicBranchMapEstablishmentResponse(
    Guid Id,
    string Name,
    string Slug,
    string? LogoUrl,
    PublicCategoryBriefResponse Category);
