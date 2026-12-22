using System.Data.Common;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Common;
using Lyria.Application.Features.PublicCatalog;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.Restrictions;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.ReadServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence;

public sealed class PublicBranchMapReadServiceTests : IDisposable
{
    // Lunes 2026-12-21 15:00 UTC = 12:00 en America/Argentina/Buenos_Aires.
    private static readonly DateTimeOffset MondayNoonBuenosAires =
        new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    private const string DefaultTimeZone = "America/Argentina/Buenos_Aires";

    private readonly SqliteFixture _fixture = new();

    #region Seed helpers

    private static async Task<EstablishmentCategoryId> SeedCategory(
        LyriaDbContext context, string? name = null, bool isActive = true)
    {
        var id = EstablishmentCategoryId.New();
        var category = EstablishmentCategory.Create(id, name ?? $"Cat-{id.Value:N}", "Desc", null, 1);
        if (!isActive)
        {
            category.Deactivate();
        }

        context.Set<EstablishmentCategory>().Add(category);
        await context.SaveChangesAsync(CancellationToken.None);
        return id;
    }

    private static async Task<EstablishmentId> SeedEstablishment(
        LyriaDbContext context,
        EstablishmentCategoryId categoryId,
        string? name = null,
        bool isActive = true,
        string? logoUrl = null)
    {
        var id = EstablishmentId.New();
        string actualName = name ?? $"Est-{id.Value:N}";
        var establishment = Establishment.Create(
            id, categoryId, actualName, $"est-{id.Value:N}", null, null, null, logoUrl, null, null);
        if (!isActive)
        {
            establishment.Deactivate();
        }

        context.Set<Establishment>().Add(establishment);
        await context.SaveChangesAsync(CancellationToken.None);
        return id;
    }

    private static async Task<EstablishmentBranchId> SeedBranch(
        LyriaDbContext context,
        EstablishmentId establishmentId,
        string? name = null,
        decimal? latitude = -34.6m,
        decimal? longitude = -58.4m,
        string? city = "Buenos Aires",
        bool isActive = true)
    {
        var id = EstablishmentBranchId.New();
        var branch = EstablishmentBranch.Create(
            id, establishmentId, name ?? $"Sede-{id.Value:N}", "Calle 1", "123", null, "Centro", city,
            "CABA", null, "Argentina", latitude, longitude, null, null, null, DefaultTimeZone);
        if (!isActive)
        {
            branch.Deactivate();
        }

        context.Set<EstablishmentBranch>().Add(branch);
        await context.SaveChangesAsync(CancellationToken.None);
        return id;
    }

    private static async Task<RestrictionId> SeedRestriction(
        LyriaDbContext context, string? name = null, bool isActive = true)
    {
        var id = RestrictionId.New();
        var restriction = Restriction.Create(id, name ?? $"Restr-{id.Value:N}", null);
        if (!isActive)
        {
            restriction.Deactivate();
        }

        context.Set<Restriction>().Add(restriction);
        await context.SaveChangesAsync(CancellationToken.None);
        return id;
    }

    private static async Task SeedBranchRestriction(
        LyriaDbContext context,
        EstablishmentBranchId branchId,
        RestrictionId restrictionId,
        RestrictionComplianceLevel level = RestrictionComplianceLevel.Guaranteed,
        bool isCertified = false,
        bool isActive = true)
    {
        var row = EstablishmentBranchRestriction.Create(branchId, restrictionId, level, isCertified, null);
        if (!isActive)
        {
            row.Deactivate();
        }

        context.Set<EstablishmentBranchRestriction>().Add(row);
        await context.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task SeedSchedule(
        LyriaDbContext context,
        EstablishmentBranchId branchId,
        TimeOnly opening,
        TimeOnly closing)
    {
        var schedule = BranchSchedule.Create(
            BranchScheduleId.New(), branchId, WeekDay.Monday, opening, closing, false, false);
        context.Set<BranchSchedule>().Add(schedule);
        await context.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<BranchImageId> SeedImage(
        LyriaDbContext context,
        EstablishmentBranchId branchId,
        bool isPrimary = false,
        int sortOrder = 0,
        bool isActive = true)
    {
        var id = BranchImageId.New();
        var image = BranchImage.Create(
            id, branchId, $"https://cdn.lyria.com/{id.Value}.jpg", $"{id.Value}.jpg", null, isPrimary, sortOrder);
        if (!isActive)
        {
            image.Deactivate();
        }

        context.Set<BranchImage>().Add(image);
        await context.SaveChangesAsync(CancellationToken.None);
        return id;
    }

    // El dominio impide guardar coordenadas incompletas o fuera de rango: se fuerzan por SQL,
    // como podría ocurrir con datos cargados fuera de la aplicación.
    private static async Task ForceCoordinates(
        LyriaDbContext context, EstablishmentBranchId branchId, decimal? latitude, decimal? longitude)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE Sedes SET Latitud = {latitude}, Longitud = {longitude} WHERE SedeId = {branchId.Value}");
    }

    private static PublicBranchMapFilter Filter(
        string? search = null,
        Guid? categoryId = null,
        string? city = null,
        Guid[]? restrictionIds = null,
        bool matchAll = true,
        int? complianceLevel = null,
        bool? isCertified = null,
        bool? openNow = null,
        decimal? lat = null,
        decimal? lng = null,
        double? radiusKm = null,
        decimal? minLat = null,
        decimal? minLng = null,
        decimal? maxLat = null,
        decimal? maxLng = null,
        int page = 1,
        int pageSize = 20) =>
        new(search, categoryId, city, restrictionIds ?? [], matchAll, complianceLevel, isCertified, openNow,
            lat, lng, radiusKm, minLat, minLng, maxLat, maxLng, page, pageSize, MondayNoonBuenosAires);

    private static PublicBranchMapReadService CreateSut(LyriaDbContext context) =>
        new(context, new BranchAvailabilityReadService(context), new RealTimeZoneService());

    private async Task<PagedResponse<PublicBranchMapItemResponse>> Run(PublicBranchMapFilter filter)
    {
        await using var context = _fixture.CreateContext();
        return await CreateSut(context).ListAsync(filter, CancellationToken.None);
    }

    private static Guid[] Ids(params RestrictionId[] ids) => ids.Select(i => i.Value).ToArray();

    private static string[] Names(PagedResponse<PublicBranchMapItemResponse> page) =>
        page.Items.Select(i => i.Name).ToArray();

    #endregion

    // ───────────────────────── Coordenadas ─────────────────────────

    [Fact]
    public async Task ListAsync_ReturnsBranchesWithValidCoordinates()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat, "Est");
        await SeedBranch(ctx, est, "Valida", -34.6m, -58.4m);

        var result = await Run(Filter());

        var item = Assert.Single(result.Items);
        Assert.Equal("Valida", item.Name);
        Assert.Equal(-34.6m, item.Location.Latitude);
        Assert.Equal(-58.4m, item.Location.Longitude);
        Assert.Null(item.DistanceKm);
    }

    [Fact]
    public async Task ListAsync_ExcludesBranchesWithoutCoordinates()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        await SeedBranch(ctx, est, "Valida");
        await SeedBranch(ctx, est, "SinCoordenadas", null, null);

        var result = await Run(Filter());

        Assert.Equal(["Valida"], Names(result));
        Assert.Equal(1, result.TotalItems);
    }

    [Theory]
    [InlineData(-34.6, null)]
    [InlineData(null, -58.4)]
    public async Task ListAsync_ExcludesIncompleteCoordinates(double? lat, double? lng)
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        await SeedBranch(ctx, est, "Valida");
        var incomplete = await SeedBranch(ctx, est, "Incompleta");
        await ForceCoordinates(ctx, incomplete, (decimal?)lat, (decimal?)lng);

        var result = await Run(Filter());

        Assert.Equal(["Valida"], Names(result));
    }

    [Theory]
    [InlineData(91, 0)]
    [InlineData(-91, 0)]
    [InlineData(0, 181)]
    [InlineData(0, -181)]
    public async Task ListAsync_ExcludesOutOfRangeCoordinates(double lat, double lng)
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        await SeedBranch(ctx, est, "Valida");
        var invalid = await SeedBranch(ctx, est, "FueraDeRango");
        await ForceCoordinates(ctx, invalid, (decimal)lat, (decimal)lng);

        var result = await Run(Filter());

        Assert.Equal(["Valida"], Names(result));
    }

    // ───────────────────────── Visibilidad ─────────────────────────

    [Fact]
    public async Task ListAsync_OnlyActiveBranchesEstablishmentsAndCategories()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var inactiveCat = await SeedCategory(ctx, isActive: false);
        var est = await SeedEstablishment(ctx, cat);
        var inactiveEst = await SeedEstablishment(ctx, cat, isActive: false);
        var estInInactiveCat = await SeedEstablishment(ctx, inactiveCat);
        await SeedBranch(ctx, est, "Visible");
        await SeedBranch(ctx, est, "SedeInactiva", isActive: false);
        await SeedBranch(ctx, inactiveEst, "EstablecimientoInactivo");
        await SeedBranch(ctx, estInInactiveCat, "CategoriaInactiva");

        var result = await Run(Filter());

        Assert.Equal(["Visible"], Names(result));
    }

    [Fact]
    public async Task ListAsync_ReturnsOneEntryPerBranch()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat, "Cadena");
        await SeedBranch(ctx, est, "Norte");
        await SeedBranch(ctx, est, "Sur");
        await SeedBranch(ctx, est, "Este");

        var result = await Run(Filter());

        Assert.Equal(3, result.Items.Count);
        Assert.Single(result.Items.Select(i => i.Establishment.Id).Distinct());
    }

    [Fact]
    public async Task ListAsync_MapsEstablishmentCategoryAddressAndRestrictions()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx, "Pizzería");
        var est = await SeedEstablishment(ctx, cat, "Don Pepe", logoUrl: "https://cdn.lyria.com/logo.png");
        var branch = await SeedBranch(ctx, est, "Centro");
        var vegan = await SeedRestriction(ctx, "Vegano");
        var celiac = await SeedRestriction(ctx, "Celíaco");
        var inactive = await SeedRestriction(ctx, "Inactiva", isActive: false);
        await SeedBranchRestriction(ctx, branch, vegan, RestrictionComplianceLevel.Partial, true);
        await SeedBranchRestriction(ctx, branch, celiac, RestrictionComplianceLevel.Guaranteed);
        await SeedBranchRestriction(ctx, branch, inactive);

        var result = await Run(Filter());

        var item = Assert.Single(result.Items);
        Assert.Equal(branch.Value, item.BranchId);
        Assert.Equal("Don Pepe", item.Establishment.Name);
        Assert.Equal(est.Value, item.Establishment.Id);
        Assert.StartsWith("est-", item.Establishment.Slug);
        Assert.Equal("https://cdn.lyria.com/logo.png", item.Establishment.LogoUrl);
        Assert.Equal("Pizzería", item.Establishment.Category.Name);
        Assert.Equal("Calle 1", item.Address.Street);
        Assert.Equal("Buenos Aires", item.Address.City);
        Assert.Equal(["Celíaco", "Vegano"], item.Restrictions.Select(r => r.Name).ToArray());
        var veganResponse = item.Restrictions.Single(r => r.Id == vegan.Value);
        Assert.Equal(2, veganResponse.ComplianceLevel);
        Assert.Equal("Parcial", veganResponse.ComplianceLevelName);
        Assert.True(veganResponse.IsCertified);
    }

    // ───────────────────────── Restricciones ─────────────────────────

    private async Task<(RestrictionId A, RestrictionId B, EstablishmentBranchId Both, EstablishmentBranchId OnlyA,
        EstablishmentBranchId OnlyB, EstablishmentBranchId None)> SeedRestrictionScenario()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var a = await SeedRestriction(ctx, "RestrA");
        var b = await SeedRestriction(ctx, "RestrB");

        // Restricciones distribuidas en sedes distintas del mismo establecimiento.
        var est = await SeedEstablishment(ctx, cat, "Cadena");
        var both = await SeedBranch(ctx, est, "Ambas");
        var onlyA = await SeedBranch(ctx, est, "SoloA");
        var onlyB = await SeedBranch(ctx, est, "SoloB");
        var none = await SeedBranch(ctx, est, "Ninguna");
        await SeedBranchRestriction(ctx, both, a);
        await SeedBranchRestriction(ctx, both, b);
        await SeedBranchRestriction(ctx, onlyA, a);
        await SeedBranchRestriction(ctx, onlyB, b);
        return (a, b, both, onlyA, onlyB, none);
    }

    [Fact]
    public async Task ListAsync_RestrictionsAll_RequiresEveryRestrictionOnTheSameBranch()
    {
        var s = await SeedRestrictionScenario();

        var result = await Run(Filter(restrictionIds: Ids(s.A, s.B), matchAll: true));

        // El establecimiento tiene A y B en total, pero solo "Ambas" las reúne en una misma sede.
        Assert.Equal(["Ambas"], Names(result));
    }

    [Fact]
    public async Task ListAsync_RestrictionsAny_ReturnsBranchesWithAtLeastOne()
    {
        var s = await SeedRestrictionScenario();

        var result = await Run(Filter(restrictionIds: Ids(s.A, s.B), matchAll: false));

        Assert.Equal(["Ambas", "SoloA", "SoloB"], Names(result).Order().ToArray());
    }

    [Fact]
    public async Task ListAsync_SingleRestriction_ReturnsBranchesWithIt()
    {
        var s = await SeedRestrictionScenario();

        var result = await Run(Filter(restrictionIds: Ids(s.A)));

        Assert.Equal(["Ambas", "SoloA"], Names(result).Order().ToArray());
    }

    [Fact]
    public async Task ListAsync_RestrictionFilter_IgnoresInactiveRows()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var activeRestriction = await SeedRestriction(ctx, "Activa");
        var inactiveRestriction = await SeedRestriction(ctx, "Desactivada", isActive: false);
        var inactiveRow = await SeedBranch(ctx, est, "FilaInactiva");
        var inactiveCatalog = await SeedBranch(ctx, est, "RestriccionInactiva");
        await SeedBranchRestriction(ctx, inactiveRow, activeRestriction, isActive: false);
        await SeedBranchRestriction(ctx, inactiveCatalog, inactiveRestriction);

        Assert.Empty((await Run(Filter(restrictionIds: Ids(activeRestriction)))).Items);
        Assert.Empty((await Run(Filter(restrictionIds: Ids(inactiveRestriction)))).Items);
    }

    [Fact]
    public async Task ListAsync_ComplianceLevelAndCertification_AreEvaluatedOnTheSameRow()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var a = await SeedRestriction(ctx, "RestrA");
        var b = await SeedRestriction(ctx, "RestrB");

        // "Cruzada": A garantizada sin certificar y B parcial certificada. Ninguna fila reúne
        // "garantizada" y "certificada" a la vez, así que no debe coincidir.
        var crossed = await SeedBranch(ctx, est, "Cruzada");
        await SeedBranchRestriction(ctx, crossed, a, RestrictionComplianceLevel.Guaranteed, false);
        await SeedBranchRestriction(ctx, crossed, b, RestrictionComplianceLevel.Partial, true);

        var match = await SeedBranch(ctx, est, "Coincide");
        await SeedBranchRestriction(ctx, match, a, RestrictionComplianceLevel.Guaranteed, true);

        var result = await Run(Filter(complianceLevel: 1, isCertified: true));

        Assert.Equal(["Coincide"], Names(result));
    }

    [Fact]
    public async Task ListAsync_ComplianceLevelWithRestrictionIds_AppliesToTheSelectedRestrictions()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var a = await SeedRestriction(ctx, "RestrA");
        var b = await SeedRestriction(ctx, "RestrB");

        var branch = await SeedBranch(ctx, est, "Mixta");
        await SeedBranchRestriction(ctx, branch, a, RestrictionComplianceLevel.Guaranteed);
        await SeedBranchRestriction(ctx, branch, b, RestrictionComplianceLevel.Partial);

        // A es garantizada: con ids [A] y nivel 1 coincide; con [A,B] (todas) y nivel 1 no, porque B es parcial.
        Assert.Single((await Run(Filter(restrictionIds: Ids(a), complianceLevel: 1))).Items);
        Assert.Empty((await Run(Filter(restrictionIds: Ids(a, b), matchAll: true, complianceLevel: 1))).Items);
        // Con "any", basta con que una de las seleccionadas cumpla el nivel.
        Assert.Single((await Run(Filter(restrictionIds: Ids(a, b), matchAll: false, complianceLevel: 1))).Items);
        // Nivel 3 no lo cumple ninguna.
        Assert.Empty((await Run(Filter(restrictionIds: Ids(a, b), matchAll: false, complianceLevel: 3))).Items);
    }

    [Fact]
    public async Task ListAsync_CertifiedFilterWithRestrictionId_ChecksThatRestriction()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var a = await SeedRestriction(ctx, "RestrA");
        var b = await SeedRestriction(ctx, "RestrB");
        var branch = await SeedBranch(ctx, est, "Sede");
        await SeedBranchRestriction(ctx, branch, a, isCertified: false);
        await SeedBranchRestriction(ctx, branch, b, isCertified: true);

        Assert.Empty((await Run(Filter(restrictionIds: Ids(a), isCertified: true))).Items);
        Assert.Single((await Run(Filter(restrictionIds: Ids(b), isCertified: true))).Items);
        Assert.Single((await Run(Filter(isCertified: false))).Items);
    }

    // ───────────────────────── Búsqueda y filtros simples ─────────────────────────

    [Fact]
    public async Task ListAsync_SearchMatchesEstablishmentOrBranchName()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var pizza = await SeedEstablishment(ctx, cat, "La Pizzería");
        var cafe = await SeedEstablishment(ctx, cat, "Café Central");
        await SeedBranch(ctx, pizza, "Sede Norte");
        await SeedBranch(ctx, cafe, "Sede Pizza Express");
        await SeedBranch(ctx, cafe, "Sede Sur");

        var result = await Run(Filter(search: "pizz"));

        Assert.Equal(["Sede Norte", "Sede Pizza Express"], Names(result).Order().ToArray());
    }

    [Fact]
    public async Task ListAsync_FiltersByCategoryAndCity()
    {
        await using var ctx = _fixture.CreateContext();
        var catA = await SeedCategory(ctx);
        var catB = await SeedCategory(ctx);
        var estA = await SeedEstablishment(ctx, catA);
        var estB = await SeedEstablishment(ctx, catB);
        await SeedBranch(ctx, estA, "A-BsAs", city: "Buenos Aires");
        await SeedBranch(ctx, estA, "A-Rosario", city: "Rosario");
        await SeedBranch(ctx, estB, "B-BsAs", city: "Buenos Aires");

        Assert.Equal(["A-BsAs", "A-Rosario"], Names(await Run(Filter(categoryId: catA.Value))).Order().ToArray());
        Assert.Equal(["A-Rosario"], Names(await Run(Filter(city: "rosario"))));
        Assert.Equal(["A-BsAs"], Names(await Run(Filter(categoryId: catA.Value, city: "Buenos Aires"))));
    }

    // ───────────────────────── Distancia, radio y límites ─────────────────────────

    // Referencia: Obelisco (-34.6037, -58.3816). Cerca ≈ 0.4 km, media ≈ 5 km, lejos = Rosario ≈ 278 km.
    private async Task SeedGeoScenario()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat, "Geo");
        await SeedBranch(ctx, est, "Lejos", -32.9442m, -60.6505m);
        await SeedBranch(ctx, est, "Media", -34.6037m, -58.4416m);
        await SeedBranch(ctx, est, "Cerca", -34.6000m, -58.3800m);
    }

    private const decimal RefLat = -34.6037m;
    private const decimal RefLng = -58.3816m;

    [Fact]
    public async Task ListAsync_WithReferencePoint_OrdersByDistanceAndReturnsDistanceKm()
    {
        await SeedGeoScenario();

        var result = await Run(Filter(lat: RefLat, lng: RefLng));

        Assert.Equal(["Cerca", "Media", "Lejos"], Names(result));
        Assert.All(result.Items, i => Assert.NotNull(i.DistanceKm));
        Assert.InRange(result.Items[0].DistanceKm!.Value, 0.3, 0.6);
        Assert.InRange(result.Items[1].DistanceKm!.Value, 5.4, 5.8);
        Assert.InRange(result.Items[2].DistanceKm!.Value, 270, 290);
        Assert.True(result.Items[0].DistanceKm < result.Items[1].DistanceKm);
    }

    [Fact]
    public async Task ListAsync_WithRadius_ExcludesBranchesBeyondIt()
    {
        await SeedGeoScenario();

        Assert.Equal(["Cerca"], Names(await Run(Filter(lat: RefLat, lng: RefLng, radiusKm: 1))));
        Assert.Equal(["Cerca", "Media"], Names(await Run(Filter(lat: RefLat, lng: RefLng, radiusKm: 10))));
        Assert.Equal(3, (await Run(Filter(lat: RefLat, lng: RefLng, radiusKm: 100 + 200))).TotalItems);
    }

    [Fact]
    public async Task ListAsync_RadiusBoundary_IsInclusive()
    {
        await SeedGeoScenario();
        var exact = (await Run(Filter(lat: RefLat, lng: RefLng))).Items.Single(i => i.Name == "Media").DistanceKm!.Value;

        // La distancia se redondea a 3 decimales: con ese radio la sede sigue dentro.
        var inside = await Run(Filter(lat: RefLat, lng: RefLng, radiusKm: exact + 0.01));
        var outside = await Run(Filter(lat: RefLat, lng: RefLng, radiusKm: exact - 0.05));

        Assert.Contains("Media", Names(inside));
        Assert.DoesNotContain("Media", Names(outside));
    }

    [Fact]
    public async Task ListAsync_WithoutReferencePoint_DistanceIsNull()
    {
        await SeedGeoScenario();

        var result = await Run(Filter());

        Assert.All(result.Items, i => Assert.Null(i.DistanceKm));
    }

    [Fact]
    public async Task ListAsync_WithBounds_ReturnsOnlyBranchesInsideThem()
    {
        await SeedGeoScenario();

        // Buenos Aires ciudad: excluye a "Lejos" (Rosario).
        var result = await Run(Filter(minLat: -34.7m, minLng: -58.6m, maxLat: -34.5m, maxLng: -58.3m));

        Assert.Equal(["Cerca", "Media"], Names(result).Order().ToArray());
        Assert.Equal(2, result.TotalItems);
    }

    [Fact]
    public async Task ListAsync_BoundsAreInclusive()
    {
        await SeedGeoScenario();

        var result = await Run(Filter(minLat: -34.6m, minLng: -58.38m, maxLat: -34.6m, maxLng: -58.38m));

        Assert.Equal(["Cerca"], Names(result));
    }

    [Fact]
    public async Task ListAsync_BoundsRadiusAndFiltersCombine()
    {
        await SeedGeoScenario();

        var result = await Run(Filter(
            lat: RefLat, lng: RefLng, radiusKm: 10,
            minLat: -34.62m, minLng: -58.5m, maxLat: -34.59m, maxLng: -58.3m,
            search: "Media"));

        Assert.Equal(["Media"], Names(result));
    }

    // ───────────────────────── Orden y paginación ─────────────────────────

    [Fact]
    public async Task ListAsync_WithoutReferencePoint_OrdersByEstablishmentThenBranchName()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var zeta = await SeedEstablishment(ctx, cat, "Zeta");
        var alfa = await SeedEstablishment(ctx, cat, "Alfa");
        await SeedBranch(ctx, zeta, "Uno");
        await SeedBranch(ctx, alfa, "Segunda");
        await SeedBranch(ctx, alfa, "Primera");

        var result = await Run(Filter());

        Assert.Equal(["Primera", "Segunda", "Uno"], Names(result));
    }

    [Fact]
    public async Task ListAsync_TiesAreBrokenDeterministicallyById()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        for (int i = 0; i < 5; i++)
        {
            // Mismo establecimiento (nombre), misma sede (nombre) y misma ubicación: solo el id desempata.
            var est = await SeedEstablishment(ctx, cat, "Mismo");
            await SeedBranch(ctx, est, "Gemela", -34.6m, -58.4m);
        }

        var first = await Run(Filter(lat: RefLat, lng: RefLng));
        var second = await Run(Filter(lat: RefLat, lng: RefLng));
        var firstNoRef = await Run(Filter());
        var secondNoRef = await Run(Filter());

        Assert.Equal(5, first.Items.Count);
        Assert.Equal(first.Items.Select(i => i.BranchId), second.Items.Select(i => i.BranchId));
        Assert.Equal(firstNoRef.Items.Select(i => i.BranchId), secondNoRef.Items.Select(i => i.BranchId));
        Assert.Equal(
            first.Items.Select(i => i.BranchId).OrderBy(id => id),
            first.Items.Select(i => i.BranchId));
    }

    [Fact]
    public async Task ListAsync_Pagination_FiltersAndOrdersBeforePaging_NoReferencePoint()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat, "Est");
        for (int i = 1; i <= 7; i++)
        {
            await SeedBranch(ctx, est, $"S{i:00}");
        }

        await SeedBranch(ctx, est, "Otra", null, null);

        var page1 = await Run(Filter(pageSize: 3, page: 1));
        var page2 = await Run(Filter(pageSize: 3, page: 2));
        var page3 = await Run(Filter(pageSize: 3, page: 3));
        var page4 = await Run(Filter(pageSize: 3, page: 4));

        Assert.Equal(["S01", "S02", "S03"], Names(page1));
        Assert.Equal(["S04", "S05", "S06"], Names(page2));
        Assert.Equal(["S07"], Names(page3));
        Assert.Empty(page4.Items);
        Assert.All(new[] { page1, page2, page3, page4 }, p => Assert.Equal(7, p.TotalItems));
        Assert.Equal(3, page1.TotalPages);
    }

    [Fact]
    public async Task ListAsync_Pagination_WithReferencePoint_PagesByDistance()
    {
        await SeedGeoScenario();

        var page1 = await Run(Filter(lat: RefLat, lng: RefLng, pageSize: 2, page: 1));
        var page2 = await Run(Filter(lat: RefLat, lng: RefLng, pageSize: 2, page: 2));

        Assert.Equal(["Cerca", "Media"], Names(page1));
        Assert.Equal(["Lejos"], Names(page2));
        Assert.Equal(3, page1.TotalItems);
        Assert.Equal(3, page2.TotalItems);
    }

    // ───────────────────────── Disponibilidad ─────────────────────────

    [Fact]
    public async Task ListAsync_IncludesAvailabilityPerBranch()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var open = await SeedBranch(ctx, est, "Abierta");
        var closed = await SeedBranch(ctx, est, "Cerrada");
        await SeedBranch(ctx, est, "SinHorario");
        await SeedSchedule(ctx, open, new TimeOnly(8, 0), new TimeOnly(17, 0));
        await SeedSchedule(ctx, closed, new TimeOnly(1, 0), new TimeOnly(2, 0));

        var result = await Run(Filter());

        Assert.True(result.Items.Single(i => i.Name == "Abierta").Availability.IsOpen);
        Assert.Equal("Open", result.Items.Single(i => i.Name == "Abierta").Availability.Status);
        Assert.False(result.Items.Single(i => i.Name == "Cerrada").Availability.IsOpen);
        var noSchedule = result.Items.Single(i => i.Name == "SinHorario").Availability;
        Assert.False(noSchedule.IsOpen);
        Assert.Equal("NoSchedule", noSchedule.Status);
    }

    [Fact]
    public async Task ListAsync_OpenNowTrue_ReturnsOnlyOpenBranches()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var open = await SeedBranch(ctx, est, "Abierta");
        var closed = await SeedBranch(ctx, est, "Cerrada");
        await SeedBranch(ctx, est, "SinHorario");
        await SeedSchedule(ctx, open, new TimeOnly(8, 0), new TimeOnly(17, 0));
        await SeedSchedule(ctx, closed, new TimeOnly(1, 0), new TimeOnly(2, 0));

        var result = await Run(Filter(openNow: true));

        Assert.Equal(["Abierta"], Names(result));
        Assert.Equal(1, result.TotalItems);
    }

    [Fact]
    public async Task ListAsync_OpenNowFalse_ReturnsBranchesNotOpen()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var open = await SeedBranch(ctx, est, "Abierta");
        var closed = await SeedBranch(ctx, est, "Cerrada");
        await SeedBranch(ctx, est, "SinHorario");
        await SeedSchedule(ctx, open, new TimeOnly(8, 0), new TimeOnly(17, 0));
        await SeedSchedule(ctx, closed, new TimeOnly(1, 0), new TimeOnly(2, 0));

        var result = await Run(Filter(openNow: false));

        Assert.Equal(["Cerrada", "SinHorario"], Names(result).Order().ToArray());
    }

    [Fact]
    public async Task ListAsync_OpenNowWithPagination_CountsOnlyMatchingBranches()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        for (int i = 1; i <= 4; i++)
        {
            var open = await SeedBranch(ctx, est, $"Abierta{i}");
            await SeedSchedule(ctx, open, new TimeOnly(8, 0), new TimeOnly(17, 0));
            await SeedBranch(ctx, est, $"Sin{i}");
        }

        var page2 = await Run(Filter(openNow: true, pageSize: 3, page: 2));

        Assert.Equal(4, page2.TotalItems);
        Assert.Equal(["Abierta4"], Names(page2));
    }

    // ───────────────────────── Imágenes ─────────────────────────

    [Fact]
    public async Task ListAsync_PrimaryImage_PrefersPrimaryActiveImage()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var branch = await SeedBranch(ctx, est);
        await SeedImage(ctx, branch, isPrimary: false, sortOrder: 0);
        var primary = await SeedImage(ctx, branch, isPrimary: true, sortOrder: 5);
        await SeedImage(ctx, branch, isPrimary: true, sortOrder: 1, isActive: false);

        var result = await Run(Filter());

        var image = Assert.Single(result.Items).PrimaryImage;
        Assert.NotNull(image);
        Assert.Equal(primary.Value, image.Id);
        Assert.True(image.IsPrimary);
    }

    [Fact]
    public async Task ListAsync_PrimaryImage_FallsBackToFirstActiveImageWithoutInventingPrimary()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var branch = await SeedBranch(ctx, est);
        await SeedImage(ctx, branch, sortOrder: 3);
        var first = await SeedImage(ctx, branch, sortOrder: 1);
        await SeedImage(ctx, branch, sortOrder: 0, isActive: false);

        var result = await Run(Filter());

        var image = Assert.Single(result.Items).PrimaryImage;
        Assert.NotNull(image);
        Assert.Equal(first.Value, image.Id);
        Assert.False(image.IsPrimary);
    }

    [Fact]
    public async Task ListAsync_BranchWithoutActiveImages_HasNullImage()
    {
        await using var ctx = _fixture.CreateContext();
        var cat = await SeedCategory(ctx);
        var est = await SeedEstablishment(ctx, cat);
        var withInactive = await SeedBranch(ctx, est, "ConInactiva");
        await SeedBranch(ctx, est, "SinImagen");
        await SeedImage(ctx, withInactive, isPrimary: true, isActive: false);

        var result = await Run(Filter());

        Assert.All(result.Items, i => Assert.Null(i.PrimaryImage));
    }

    // ───────────────────────── Consultas ─────────────────────────

    [Fact]
    public async Task ListAsync_QueryCount_DoesNotGrowWithPageSize()
    {
        await using (var ctx = _fixture.CreateContext())
        {
            var cat = await SeedCategory(ctx);
            var r = await SeedRestriction(ctx, "RestrR");
            for (int e = 0; e < 4; e++)
            {
                var est = await SeedEstablishment(ctx, cat);
                for (int b = 0; b < 5; b++)
                {
                    var branch = await SeedBranch(ctx, est, $"S{e}-{b}", -34.6m + b / 100m, -58.4m);
                    await SeedImage(ctx, branch, isPrimary: true);
                    await SeedBranchRestriction(ctx, branch, r);
                    await SeedSchedule(ctx, branch, new TimeOnly(8, 0), new TimeOnly(17, 0));
                }
            }
        }

        int small = await CountCommands(Filter(pageSize: 2));
        int large = await CountCommands(Filter(pageSize: 20));
        int withReference = await CountCommands(Filter(lat: RefLat, lng: RefLng, pageSize: 20));
        int withOpenNow = await CountCommands(Filter(openNow: true, pageSize: 20));

        // Número constante de consultas, independiente de cuántas sedes devuelva la página.
        Assert.Equal(small, large);
        Assert.InRange(large, 1, 14);
        Assert.InRange(withReference, 1, 14);
        Assert.InRange(withOpenNow, 1, 14);
    }

    private async Task<int> CountCommands(PublicBranchMapFilter filter)
    {
        var counter = new CommandCounter();
        var options = new DbContextOptionsBuilder<LyriaDbContext>(_fixture.Options)
            .AddInterceptors(counter)
            .Options;

        await using var context = new LyriaDbContext(options, _fixture.TimeProvider);
        var result = await CreateSut(context).ListAsync(filter, CancellationToken.None);
        Assert.NotEmpty(result.Items);
        return counter.Count;
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class RealTimeZoneService : ITimeZoneService
    {
        public bool IsValid(string timeZoneId)
        {
            try
            {
                TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
                return true;
            }
            catch (TimeZoneNotFoundException)
            {
                return false;
            }
        }

        public DateTime ConvertUtcToLocal(DateTimeOffset utcDateTime, string timeZoneId)
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return TimeZoneInfo.ConvertTime(utcDateTime, tz).DateTime;
        }
    }

    public void Dispose() => _fixture.Dispose();
}
