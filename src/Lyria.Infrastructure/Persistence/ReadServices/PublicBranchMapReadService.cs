using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common;
using Lyria.Application.Features.BranchSchedules;
using Lyria.Application.Features.PublicCatalog;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.Restrictions;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.ReadServices;

internal sealed class PublicBranchMapReadService(
    LyriaDbContext dbContext,
    IBranchAvailabilityReadService availabilityReadService,
    ITimeZoneService timeZoneService)
    : IPublicBranchMapReadService
{
    // Datos mínimos para filtrar, calcular distancia y ordenar antes de paginar.
    private sealed record Candidate(
        EstablishmentBranchId BranchId,
        string BranchName,
        string EstablishmentName,
        decimal Latitude,
        decimal Longitude);

    private sealed record DetailRow(
        EstablishmentBranchId BranchId,
        string BranchName,
        string Street,
        string? Number,
        string? AddressComplement,
        string? Neighborhood,
        string? City,
        string? Province,
        string? PostalCode,
        string? Country,
        decimal Latitude,
        decimal Longitude,
        EstablishmentId EstablishmentId,
        string EstablishmentName,
        string Slug,
        string? LogoUrl,
        EstablishmentCategoryId CategoryId,
        string CategoryName);

    public async Task<PagedResponse<PublicBranchMapItemResponse>> ListAsync(
        PublicBranchMapFilter filter,
        CancellationToken cancellationToken)
    {
        // El orden por distancia y el filtro de disponibilidad no se expresan en SQL:
        // en ese caso se cargan solo los datos mínimos de los candidatos y se pagina en memoria.
        bool needsMemoryPass = filter.HasReferencePoint || filter.OpenNow.HasValue;

        IQueryable<Candidate> candidates = BuildCandidateQuery(filter, orderInSql: !needsMemoryPass);

        List<Candidate> page;
        int totalItems;
        Dictionary<EstablishmentBranchId, double>? distances = null;
        Dictionary<EstablishmentBranchId, PublicBranchAvailabilityResponse>? availabilities = null;

        if (!needsMemoryPass)
        {
            totalItems = await candidates.CountAsync(cancellationToken);

            page = await candidates
                .Skip((filter.Page - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .ToListAsync(cancellationToken);
        }
        else
        {
            List<Candidate> all = await candidates.ToListAsync(cancellationToken);

            if (filter.HasReferencePoint)
            {
                double refLat = (double)filter.Latitude!.Value;
                double refLng = (double)filter.Longitude!.Value;

                distances = all.ToDictionary(
                    c => c.BranchId,
                    c => GeoDistance.HaversineKm(refLat, refLng, (double)c.Latitude, (double)c.Longitude));

                if (filter.RadiusKm.HasValue)
                {
                    all = all.Where(c => distances[c.BranchId] <= filter.RadiusKm.Value).ToList();
                }
            }

            if (filter.OpenNow.HasValue)
            {
                availabilities = await ComputeAvailabilityAsync(
                    all.Select(c => c.BranchId).ToList(), filter.EvaluatedAtUtc, cancellationToken);

                bool wantOpen = filter.OpenNow.Value;
                all = all.Where(c => availabilities[c.BranchId].IsOpen == wantOpen).ToList();
            }

            totalItems = all.Count;

            IOrderedEnumerable<Candidate> ordered = distances is not null
                ? all.OrderBy(c => distances[c.BranchId])
                : all.OrderBy(c => 0);

            page = ordered
                .ThenBy(c => c.EstablishmentName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.BranchName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.BranchId.Value)
                .Skip((filter.Page - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .ToList();
        }

        if (page.Count == 0)
        {
            return new PagedResponse<PublicBranchMapItemResponse>([], filter.Page, filter.PageSize, totalItems);
        }

        var pageIds = page.Select(c => c.BranchId).ToList();

        List<DetailRow> details = await LoadDetailsAsync(pageIds, cancellationToken);
        Dictionary<EstablishmentBranchId, PublicBranchImageResponse> images =
            await LoadImagesAsync(pageIds, cancellationToken);
        Dictionary<EstablishmentBranchId, IReadOnlyList<PublicBranchRestrictionResponse>> restrictions =
            await LoadRestrictionsAsync(pageIds, cancellationToken);

        availabilities ??= await ComputeAvailabilityAsync(pageIds, filter.EvaluatedAtUtc, cancellationToken);

        Dictionary<EstablishmentBranchId, DetailRow> detailsById = details.ToDictionary(d => d.BranchId);

        var items = new List<PublicBranchMapItemResponse>(page.Count);
        foreach (Candidate candidate in page)
        {
            // La sede pudo desactivarse entre ambas lecturas: se omite en lugar de inventar datos.
            if (!detailsById.TryGetValue(candidate.BranchId, out DetailRow? d))
            {
                continue;
            }

            items.Add(new PublicBranchMapItemResponse(
                d.BranchId.Value,
                d.BranchName,
                new PublicBranchMapEstablishmentResponse(
                    d.EstablishmentId.Value,
                    d.EstablishmentName,
                    d.Slug,
                    d.LogoUrl,
                    new PublicCategoryBriefResponse(d.CategoryId.Value, d.CategoryName)),
                new PublicBranchLocationResponse(d.Latitude, d.Longitude),
                new PublicBranchAddressResponse(
                    d.Street, d.Number, d.AddressComplement, d.Neighborhood,
                    d.City, d.Province, d.PostalCode, d.Country),
                images.GetValueOrDefault(d.BranchId),
                restrictions.GetValueOrDefault(d.BranchId, []),
                availabilities.TryGetValue(d.BranchId, out PublicBranchAvailabilityResponse? availability)
                    ? availability
                    : PublicBranchAvailabilityResponse.CreateNoSchedule(filter.EvaluatedAtUtc),
                distances is not null ? Math.Round(distances[d.BranchId], 3) : null));
        }

        return new PagedResponse<PublicBranchMapItemResponse>(items, filter.Page, filter.PageSize, totalItems);
    }

    private IQueryable<Candidate> BuildCandidateQuery(PublicBranchMapFilter filter, bool orderInSql)
    {
        // Solo sedes activas de establecimientos y categorías activos, con coordenadas completas y en rango.
        var query = dbContext.Set<EstablishmentBranch>()
            .AsNoTracking()
            .Where(b => b.IsActive
                        && b.Latitude != null && b.Longitude != null
                        && b.Latitude >= -90m && b.Latitude <= 90m
                        && b.Longitude >= -180m && b.Longitude <= 180m)
            .Join(
                dbContext.Set<Establishment>().AsNoTracking().Where(e => e.IsActive),
                b => b.EstablishmentId,
                e => e.Id,
                (b, e) => new { Branch = b, Establishment = e })
            .Join(
                dbContext.Set<EstablishmentCategory>().AsNoTracking().Where(c => c.IsActive),
                x => x.Establishment.CategoryId,
                c => c.Id,
                (x, c) => new { x.Branch, x.Establishment, Category = c });

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            string search = filter.Search;
            query = query.Where(x =>
                EF.Functions.Like(x.Establishment.Name, $"%{search}%") ||
                EF.Functions.Like(x.Branch.Name, $"%{search}%"));
        }

        if (filter.CategoryId.HasValue)
        {
            var categoryId = new EstablishmentCategoryId(filter.CategoryId.Value);
            query = query.Where(x => x.Establishment.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(filter.City))
        {
            string city = filter.City;
            query = query.Where(x => x.Branch.City != null && EF.Functions.Like(x.Branch.City, city));
        }

        // Restricciones: todas las condiciones se evalúan sobre las mismas filas de SedesRestricciones.
        List<RestrictionId> restrictionIds = filter.RestrictionIds.Select(id => new RestrictionId(id)).ToList();
        bool hasRestrictionFilter = restrictionIds.Count > 0
                                    || filter.ComplianceLevel.HasValue
                                    || filter.IsCertified.HasValue;

        if (hasRestrictionFilter)
        {
            IQueryable<EstablishmentBranchRestriction> rows = dbContext.Set<EstablishmentBranchRestriction>()
                .AsNoTracking()
                .Where(br => br.IsActive
                             && dbContext.Set<Restriction>().Any(r => r.Id == br.RestrictionId && r.IsActive));

            if (restrictionIds.Count > 0)
            {
                rows = rows.Where(br => restrictionIds.Contains(br.RestrictionId));
            }

            if (filter.ComplianceLevel.HasValue)
            {
                int level = filter.ComplianceLevel.Value;
                rows = rows.Where(br => (int)br.ComplianceLevel == level);
            }

            if (filter.IsCertified.HasValue)
            {
                bool certified = filter.IsCertified.Value;
                rows = rows.Where(br => br.IsCertified == certified);
            }

            if (filter.MatchAllRestrictions && restrictionIds.Count > 0)
            {
                // La clave (SedeId, RestriccionId) es única: tantas filas como restricciones pedidas.
                int required = restrictionIds.Count;
                query = query.Where(x => rows.Count(br => br.BranchId == x.Branch.Id) == required);
            }
            else
            {
                query = query.Where(x => rows.Any(br => br.BranchId == x.Branch.Id));
            }
        }

        // Límites visibles del mapa.
        if (filter.HasBounds)
        {
            decimal minLat = filter.MinLatitude!.Value;
            decimal maxLat = filter.MaxLatitude!.Value;
            decimal minLng = filter.MinLongitude!.Value;
            decimal maxLng = filter.MaxLongitude!.Value;

            query = query.Where(x => x.Branch.Latitude >= minLat && x.Branch.Latitude <= maxLat
                                     && x.Branch.Longitude >= minLng && x.Branch.Longitude <= maxLng);
        }

        // Prefiltro del radio: reduce los candidatos en SQL; la distancia exacta se refina luego.
        if (filter.HasReferencePoint && filter.RadiusKm.HasValue)
        {
            var box = GeoDistance.BoundingBox(
                (double)filter.Latitude!.Value, (double)filter.Longitude!.Value, filter.RadiusKm.Value);

            decimal boxMinLat = box.MinLat;
            decimal boxMaxLat = box.MaxLat;
            query = query.Where(x => x.Branch.Latitude >= boxMinLat && x.Branch.Latitude <= boxMaxLat);

            if (box.MinLng.HasValue && box.MaxLng.HasValue)
            {
                decimal boxMinLng = box.MinLng.Value;
                decimal boxMaxLng = box.MaxLng.Value;
                query = query.Where(x => x.Branch.Longitude >= boxMinLng && x.Branch.Longitude <= boxMaxLng);
            }
        }

        if (orderInSql)
        {
            // Orden determinista: establecimiento, sede e identificador.
            query = query
                .OrderBy(x => x.Establishment.Name)
                .ThenBy(x => x.Branch.Name)
                .ThenBy(x => x.Branch.Id);
        }

        return query.Select(x => new Candidate(
            x.Branch.Id,
            x.Branch.Name,
            x.Establishment.Name,
            x.Branch.Latitude!.Value,
            x.Branch.Longitude!.Value));
    }

    private async Task<List<DetailRow>> LoadDetailsAsync(
        List<EstablishmentBranchId> branchIds,
        CancellationToken cancellationToken)
    {
        return await dbContext.Set<EstablishmentBranch>()
            .AsNoTracking()
            .Where(b => branchIds.Contains(b.Id) && b.IsActive && b.Latitude != null && b.Longitude != null)
            .Join(
                dbContext.Set<Establishment>().AsNoTracking().Where(e => e.IsActive),
                b => b.EstablishmentId,
                e => e.Id,
                (b, e) => new { Branch = b, Establishment = e })
            .Join(
                dbContext.Set<EstablishmentCategory>().AsNoTracking().Where(c => c.IsActive),
                x => x.Establishment.CategoryId,
                c => c.Id,
                (x, c) => new DetailRow(
                    x.Branch.Id,
                    x.Branch.Name,
                    x.Branch.Street,
                    x.Branch.Number,
                    x.Branch.AddressComplement,
                    x.Branch.Neighborhood,
                    x.Branch.City,
                    x.Branch.Province,
                    x.Branch.PostalCode,
                    x.Branch.Country,
                    x.Branch.Latitude!.Value,
                    x.Branch.Longitude!.Value,
                    x.Establishment.Id,
                    x.Establishment.Name,
                    x.Establishment.Slug,
                    x.Establishment.LogoUrl,
                    c.Id,
                    c.Name))
            .ToListAsync(cancellationToken);
    }

    private async Task<Dictionary<EstablishmentBranchId, PublicBranchImageResponse>> LoadImagesAsync(
        List<EstablishmentBranchId> branchIds,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.Set<BranchImage>()
            .AsNoTracking()
            .Where(i => branchIds.Contains(i.BranchId) && i.IsActive)
            .Select(i => new
            {
                i.BranchId,
                ImageId = i.Id.Value,
                i.Url,
                i.AlternativeText,
                i.IsPrimary,
                i.SortOrder,
                i.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);

        // Principal primero; sin principal, la primera por orden. Desempate estable por fecha e id.
        return rows
            .GroupBy(i => i.BranchId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var best = g.OrderByDescending(i => i.IsPrimary)
                        .ThenBy(i => i.SortOrder)
                        .ThenBy(i => i.CreatedAtUtc)
                        .ThenBy(i => i.ImageId)
                        .First();

                    return new PublicBranchImageResponse(
                        best.ImageId, best.Url, best.AlternativeText, best.IsPrimary, best.SortOrder);
                });
    }

    private async Task<Dictionary<EstablishmentBranchId, IReadOnlyList<PublicBranchRestrictionResponse>>>
        LoadRestrictionsAsync(
            List<EstablishmentBranchId> branchIds,
            CancellationToken cancellationToken)
    {
        var rows = await dbContext.Set<EstablishmentBranchRestriction>()
            .AsNoTracking()
            .Where(br => branchIds.Contains(br.BranchId) && br.IsActive)
            .Join(
                dbContext.Set<Restriction>().AsNoTracking().Where(r => r.IsActive),
                br => br.RestrictionId,
                r => r.Id,
                (br, r) => new
                {
                    br.BranchId,
                    RestrictionId = r.Id.Value,
                    r.Name,
                    r.Description,
                    br.ComplianceLevel,
                    br.IsCertified,
                    br.Observation
                })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.BranchId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.RestrictionId)
                    .Select(r => new PublicBranchRestrictionResponse(
                        r.RestrictionId, r.Name, r.Description,
                        (int)r.ComplianceLevel,
                        PublicEstablishmentReadService.GetComplianceLevelName(r.ComplianceLevel),
                        r.IsCertified, r.Observation))
                    .ToList() as IReadOnlyList<PublicBranchRestrictionResponse>);
    }

    private async Task<Dictionary<EstablishmentBranchId, PublicBranchAvailabilityResponse>> ComputeAvailabilityAsync(
        List<EstablishmentBranchId> branchIds,
        DateTimeOffset evaluatedAtUtc,
        CancellationToken cancellationToken)
    {
        var contexts = await availabilityReadService.GetAvailabilityContextsAsync(
            branchIds, evaluatedAtUtc, timeZoneService, cancellationToken);

        var result = new Dictionary<EstablishmentBranchId, PublicBranchAvailabilityResponse>(branchIds.Count);
        foreach (EstablishmentBranchId branchId in branchIds)
        {
            if (!contexts.TryGetValue(branchId, out BranchAvailabilityContext? context))
            {
                result[branchId] = PublicBranchAvailabilityResponse.CreateNoSchedule(evaluatedAtUtc);
                continue;
            }

            DateTime localDateTime = timeZoneService.ConvertUtcToLocal(evaluatedAtUtc, context.TimeZoneId);
            var availability = BranchAvailabilityCalculator.Calculate(
                localDateTime, context.PreviousDaySchedule, context.CurrentDaySchedule);

            result[branchId] = PublicBranchAvailabilityMapper.BuildResponse(
                availability, evaluatedAtUtc, localDateTime, context.TimeZoneId,
                DateOnly.FromDateTime(localDateTime));
        }

        return result;
    }
}
