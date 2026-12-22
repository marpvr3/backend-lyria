using FluentValidation;
using Lyria.Domain.Establishments.Branches;

namespace Lyria.Application.Features.PublicCatalog.GetBranchesMap;

public sealed class GetPublicBranchesMapQueryValidator
    : AbstractValidator<GetPublicBranchesMapQuery>
{
    public const string MatchAll = "all";
    public const string MatchAny = "any";

    /// <summary>Radio máximo de búsqueda en kilómetros.</summary>
    public const double MaxRadiusKm = 100;

    /// <summary>Cantidad máxima de restricciones por consulta.</summary>
    public const int MaxRestrictionIds = 10;

    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 150;

    private static readonly int[] AllowedComplianceLevels = [1, 2, 3];

    public GetPublicBranchesMapQueryValidator()
    {
        RuleFor(x => x.Page)
            .GreaterThanOrEqualTo(1)
            .WithMessage("La página debe ser al menos 1.");

        RuleFor(x => x.PageSize)
            .GreaterThanOrEqualTo(1)
            .WithMessage("El tamaño de página debe ser al menos 1.")
            .LessThanOrEqualTo(MaxPageSize)
            .WithMessage($"El tamaño de página no puede superar {MaxPageSize}.");

        RuleFor(x => x.Search)
            .MaximumLength(MaxSearchLength)
            .WithMessage($"La búsqueda no puede superar los {MaxSearchLength} caracteres.");

        RuleFor(x => x.City)
            .MaximumLength(EstablishmentBranch.CityMaxLength)
            .WithMessage($"La ciudad no puede superar los {EstablishmentBranch.CityMaxLength} caracteres.");

        RuleFor(x => x.ComplianceLevel)
            .Must(value => value is null || AllowedComplianceLevels.Contains(value.Value))
            .WithMessage(x => $"El nivel de cumplimiento '{x.ComplianceLevel}' no es válido. Valores permitidos: 1 (Garantizado), 2 (Parcial), 3 (Bajo solicitud).");

        RuleFor(x => x.RestrictionMatch)
            .Must(value => string.IsNullOrWhiteSpace(value)
                           || string.Equals(value.Trim(), MatchAll, StringComparison.OrdinalIgnoreCase)
                           || string.Equals(value.Trim(), MatchAny, StringComparison.OrdinalIgnoreCase))
            .WithMessage($"restrictionMatch no es válido. Valores permitidos: {MatchAll}, {MatchAny}.");

        RuleFor(x => x.RestrictionIds)
            .Must(ids => ids is null || ids.Count <= MaxRestrictionIds)
            .WithMessage($"No se pueden indicar más de {MaxRestrictionIds} restricciones.")
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Los identificadores de restricción no pueden ser vacíos.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count)
            .WithMessage("Los identificadores de restricción no pueden repetirse.");

        // Punto de referencia del usuario
        RuleFor(x => x.Lat)
            .Must((x, _) => x.Lat.HasValue == x.Lng.HasValue)
            .WithMessage("lat y lng deben enviarse juntos.");

        RuleFor(x => x.Lat)
            .InclusiveBetween(-90m, 90m)
            .WithMessage("lat debe estar entre -90 y 90.")
            .When(x => x.Lat.HasValue);

        RuleFor(x => x.Lng)
            .InclusiveBetween(-180m, 180m)
            .WithMessage("lng debe estar entre -180 y 180.")
            .When(x => x.Lng.HasValue);

        RuleFor(x => x.RadiusKm)
            .Must(value => double.IsFinite(value!.Value) && value.Value > 0 && value.Value <= MaxRadiusKm)
            .WithMessage($"radiusKm debe ser mayor que 0 y no superar {MaxRadiusKm} km.")
            .When(x => x.RadiusKm.HasValue);

        RuleFor(x => x.RadiusKm)
            .Must((x, _) => x.Lat.HasValue && x.Lng.HasValue)
            .WithMessage("radiusKm requiere lat y lng.")
            .When(x => x.RadiusKm.HasValue);

        // Límites visibles del mapa
        RuleFor(x => x.MinLat)
            .Must((x, _) => new[] { x.MinLat, x.MinLng, x.MaxLat, x.MaxLng }.Count(v => v.HasValue) is 0 or 4)
            .WithMessage("minLat, minLng, maxLat y maxLng deben enviarse juntos.");

        RuleFor(x => x.MinLat)
            .InclusiveBetween(-90m, 90m)
            .WithMessage("minLat debe estar entre -90 y 90.")
            .When(x => x.MinLat.HasValue);

        RuleFor(x => x.MaxLat)
            .InclusiveBetween(-90m, 90m)
            .WithMessage("maxLat debe estar entre -90 y 90.")
            .When(x => x.MaxLat.HasValue);

        RuleFor(x => x.MinLng)
            .InclusiveBetween(-180m, 180m)
            .WithMessage("minLng debe estar entre -180 y 180.")
            .When(x => x.MinLng.HasValue);

        RuleFor(x => x.MaxLng)
            .InclusiveBetween(-180m, 180m)
            .WithMessage("maxLng debe estar entre -180 y 180.")
            .When(x => x.MaxLng.HasValue);

        RuleFor(x => x.MinLat)
            .Must((x, _) => x.MinLat!.Value <= x.MaxLat!.Value)
            .WithMessage("minLat no puede ser mayor que maxLat.")
            .When(x => x.MinLat.HasValue && x.MaxLat.HasValue);

        RuleFor(x => x.MinLng)
            .Must((x, _) => x.MinLng!.Value <= x.MaxLng!.Value)
            .WithMessage("minLng no puede ser mayor que maxLng; los límites que cruzan el antimeridiano no están soportados.")
            .When(x => x.MinLng.HasValue && x.MaxLng.HasValue);
    }
}
