namespace Lyria.Application.Features.PublicCatalog;

/// <summary>
/// Filtros normalizados para la consulta pública de sedes en el mapa.
/// </summary>
/// <remarks>
/// <see cref="Latitude"/> y <see cref="Longitude"/> son el punto de referencia del usuario;
/// <c>Min*</c> y <c>Max*</c> son los límites visibles del mapa. Cada grupo llega completo o ausente.
/// </remarks>
public sealed record PublicBranchMapFilter(
    string? Search,
    Guid? CategoryId,
    string? City,
    IReadOnlyList<Guid> RestrictionIds,
    bool MatchAllRestrictions,
    int? ComplianceLevel,
    bool? IsCertified,
    bool? OpenNow,
    decimal? Latitude,
    decimal? Longitude,
    double? RadiusKm,
    decimal? MinLatitude,
    decimal? MinLongitude,
    decimal? MaxLatitude,
    decimal? MaxLongitude,
    int Page,
    int PageSize,
    DateTimeOffset EvaluatedAtUtc)
{
    public bool HasReferencePoint => Latitude.HasValue && Longitude.HasValue;

    public bool HasBounds => MinLatitude.HasValue;
}
