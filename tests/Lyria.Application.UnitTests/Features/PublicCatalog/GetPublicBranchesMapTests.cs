using FluentValidation.TestHelper;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Common;
using Lyria.Application.Features.PublicCatalog;
using Lyria.Application.Features.PublicCatalog.GetBranchesMap;
using Xunit;

namespace Lyria.Application.UnitTests.Features.PublicCatalog;

public sealed class GetPublicBranchesMapTests
{
    private readonly GetPublicBranchesMapQueryValidator _validator = new();

    private static GetPublicBranchesMapQuery Query(
        string? search = null,
        IReadOnlyList<Guid>? restrictionIds = null,
        string? restrictionMatch = null,
        int? complianceLevel = null,
        decimal? lat = null,
        decimal? lng = null,
        double? radiusKm = null,
        decimal? minLat = null,
        decimal? minLng = null,
        decimal? maxLat = null,
        decimal? maxLng = null,
        int page = 1,
        int pageSize = 20) =>
        new(search, null, null, restrictionIds, restrictionMatch, complianceLevel, null, null,
            lat, lng, radiusKm, minLat, minLng, maxLat, maxLng, page, pageSize);

    [Fact]
    public void Validator_DefaultQuery_IsValid()
    {
        _validator.TestValidate(Query()).ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(-1, 20)]
    public void Validator_InvalidPage_HasError(int page, int pageSize)
    {
        _validator.TestValidate(Query(page: page, pageSize: pageSize)).ShouldHaveValidationErrorFor(x => x.Page);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Validator_PageSizeOutOfRange_HasError(int pageSize)
    {
        _validator.TestValidate(Query(pageSize: pageSize)).ShouldHaveValidationErrorFor(x => x.PageSize);
    }

    [Fact]
    public void Validator_PageSize100_IsValid()
    {
        _validator.TestValidate(Query(pageSize: 100)).ShouldNotHaveValidationErrorFor(x => x.PageSize);
    }

    [Fact]
    public void Validator_SearchTooLong_HasError()
    {
        _validator.TestValidate(Query(search: new string('a', 151))).ShouldHaveValidationErrorFor(x => x.Search);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Validator_InvalidComplianceLevel_HasError(int level)
    {
        _validator.TestValidate(Query(complianceLevel: level)).ShouldHaveValidationErrorFor(x => x.ComplianceLevel);
    }

    [Theory]
    [InlineData("all")]
    [InlineData("ANY")]
    [InlineData(null)]
    public void Validator_ValidRestrictionMatch_IsValid(string? match)
    {
        _validator.TestValidate(Query(restrictionMatch: match))
            .ShouldNotHaveValidationErrorFor(x => x.RestrictionMatch);
    }

    [Fact]
    public void Validator_InvalidRestrictionMatch_HasError()
    {
        _validator.TestValidate(Query(restrictionMatch: "some"))
            .ShouldHaveValidationErrorFor(x => x.RestrictionMatch);
    }

    [Fact]
    public void Validator_DuplicateRestrictionIds_HasError()
    {
        Guid id = Guid.NewGuid();

        _validator.TestValidate(Query(restrictionIds: [id, id]))
            .ShouldHaveValidationErrorFor(x => x.RestrictionIds)
            .WithErrorMessage("Los identificadores de restricción no pueden repetirse.");
    }

    [Fact]
    public void Validator_EmptyRestrictionId_HasError()
    {
        _validator.TestValidate(Query(restrictionIds: [Guid.Empty]))
            .ShouldHaveValidationErrorFor(x => x.RestrictionIds);
    }

    [Fact]
    public void Validator_TooManyRestrictionIds_HasError()
    {
        Guid[] ids = Enumerable.Range(0, GetPublicBranchesMapQueryValidator.MaxRestrictionIds + 1)
            .Select(_ => Guid.NewGuid())
            .ToArray();

        _validator.TestValidate(Query(restrictionIds: ids)).ShouldHaveValidationErrorFor(x => x.RestrictionIds);
    }

    [Fact]
    public void Validator_MaxRestrictionIds_IsValid()
    {
        Guid[] ids = Enumerable.Range(0, GetPublicBranchesMapQueryValidator.MaxRestrictionIds)
            .Select(_ => Guid.NewGuid())
            .ToArray();

        _validator.TestValidate(Query(restrictionIds: ids)).ShouldNotHaveValidationErrorFor(x => x.RestrictionIds);
    }

    [Fact]
    public void Validator_LatWithoutLng_HasError()
    {
        _validator.TestValidate(Query(lat: 4.6m)).ShouldHaveValidationErrorFor(x => x.Lat);
    }

    [Fact]
    public void Validator_LngWithoutLat_HasError()
    {
        _validator.TestValidate(Query(lng: -74m)).ShouldHaveValidationErrorFor(x => x.Lat);
    }

    [Theory]
    [InlineData(90.1, 0)]
    [InlineData(-90.1, 0)]
    public void Validator_LatOutOfRange_HasError(double lat, double lng)
    {
        _validator.TestValidate(Query(lat: (decimal)lat, lng: (decimal)lng)).ShouldHaveValidationErrorFor(x => x.Lat);
    }

    [Theory]
    [InlineData(0, 180.1)]
    [InlineData(0, -180.1)]
    public void Validator_LngOutOfRange_HasError(double lat, double lng)
    {
        _validator.TestValidate(Query(lat: (decimal)lat, lng: (decimal)lng)).ShouldHaveValidationErrorFor(x => x.Lng);
    }

    [Fact]
    public void Validator_LatAndLngWithoutRadius_IsValid()
    {
        _validator.TestValidate(Query(lat: -34.6m, lng: -58.4m)).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validator_RadiusWithoutReferencePoint_HasError()
    {
        _validator.TestValidate(Query(radiusKm: 5)).ShouldHaveValidationErrorFor(x => x.RadiusKm);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Validator_RadiusOutOfRange_HasError(double radius)
    {
        _validator.TestValidate(Query(lat: 1m, lng: 1m, radiusKm: radius)).ShouldHaveValidationErrorFor(x => x.RadiusKm);
    }

    [Fact]
    public void Validator_MaxRadius_IsValid()
    {
        _validator
            .TestValidate(Query(lat: 1m, lng: 1m, radiusKm: GetPublicBranchesMapQueryValidator.MaxRadiusKm))
            .ShouldNotHaveValidationErrorFor(x => x.RadiusKm);
    }

    [Fact]
    public void Validator_CompleteBounds_IsValid()
    {
        _validator.TestValidate(Query(minLat: -35m, minLng: -59m, maxLat: -34m, maxLng: -58m))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(1, 0, 0, 0)]
    [InlineData(1, 1, 0, 0)]
    [InlineData(1, 1, 1, 0)]
    public void Validator_PartialBounds_HasError(int a, int b, int c, int d)
    {
        var query = Query(
            minLat: a == 1 ? -35m : null,
            minLng: b == 1 ? -59m : null,
            maxLat: c == 1 ? -34m : null,
            maxLng: d == 1 ? -58m : null);

        _validator.TestValidate(query).ShouldHaveValidationErrorFor(x => x.MinLat);
    }

    [Fact]
    public void Validator_MinLatGreaterThanMaxLat_HasError()
    {
        _validator.TestValidate(Query(minLat: 10m, minLng: 0m, maxLat: 5m, maxLng: 1m))
            .ShouldHaveValidationErrorFor(x => x.MinLat);
    }

    [Fact]
    public void Validator_MinLngGreaterThanMaxLng_HasError()
    {
        _validator.TestValidate(Query(minLat: 0m, minLng: 10m, maxLat: 1m, maxLng: 5m))
            .ShouldHaveValidationErrorFor(x => x.MinLng);
    }

    [Fact]
    public void Validator_BoundsOutOfRange_HasErrors()
    {
        var result = _validator.TestValidate(Query(minLat: -91m, minLng: -181m, maxLat: 91m, maxLng: 181m));

        result.ShouldHaveValidationErrorFor(x => x.MinLat);
        result.ShouldHaveValidationErrorFor(x => x.MinLng);
        result.ShouldHaveValidationErrorFor(x => x.MaxLat);
        result.ShouldHaveValidationErrorFor(x => x.MaxLng);
    }

    // --- Handler ---

    [Fact]
    public async Task Handler_NormalizesFilterAndDefaultsToMatchAll()
    {
        var readService = new CapturingReadService();
        var now = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var handler = new GetPublicBranchesMapQueryHandler(readService, new FixedTimeProvider(now));
        Guid id = Guid.NewGuid();

        var result = await handler.Handle(
            Query(search: "  pizza ", restrictionIds: [id], pageSize: 5), CancellationToken.None);

        Assert.True(result.IsSuccess);
        PublicBranchMapFilter filter = Assert.IsType<PublicBranchMapFilter>(readService.Filter);
        Assert.Equal("pizza", filter.Search);
        Assert.True(filter.MatchAllRestrictions);
        Assert.Equal([id], filter.RestrictionIds);
        Assert.Equal(5, filter.PageSize);
        Assert.Equal(now, filter.EvaluatedAtUtc);
    }

    [Theory]
    [InlineData("any", false)]
    [InlineData(" ANY ", false)]
    [InlineData("all", true)]
    [InlineData(null, true)]
    public async Task Handler_MapsRestrictionMatch(string? match, bool expectedAll)
    {
        var readService = new CapturingReadService();
        var handler = new GetPublicBranchesMapQueryHandler(readService, TimeProvider.System);

        await handler.Handle(Query(restrictionMatch: match), CancellationToken.None);

        Assert.Equal(expectedAll, readService.Filter!.MatchAllRestrictions);
    }

    [Fact]
    public async Task Handler_BlankSearchBecomesNull()
    {
        var readService = new CapturingReadService();
        var handler = new GetPublicBranchesMapQueryHandler(readService, TimeProvider.System);

        await handler.Handle(Query(search: "   "), CancellationToken.None);

        Assert.Null(readService.Filter!.Search);
    }

    // --- Haversine ---

    [Fact]
    public void Haversine_SamePoint_IsZero()
    {
        Assert.Equal(0, GeoDistance.HaversineKm(-34.6, -58.4, -34.6, -58.4), 6);
    }

    [Fact]
    public void Haversine_OneDegreeOfLatitude_IsAbout111Km()
    {
        Assert.InRange(GeoDistance.HaversineKm(0, 0, 1, 0), 111.0, 111.4);
    }

    [Fact]
    public void Haversine_BuenosAiresToMontevideo_MatchesKnownDistance()
    {
        // Distancia ortodrómica conocida: ~205 km.
        Assert.InRange(GeoDistance.HaversineKm(-34.6037, -58.3816, -34.9011, -56.1645), 200, 210);
    }

    [Fact]
    public void Haversine_IsSymmetric()
    {
        Assert.Equal(
            GeoDistance.HaversineKm(10, 20, -30, 40),
            GeoDistance.HaversineKm(-30, 40, 10, 20),
            9);
    }

    [Fact]
    public void Haversine_AcrossAntimeridian_IsShort()
    {
        Assert.InRange(GeoDistance.HaversineKm(0, 179.9, 0, -179.9), 20, 25);
    }

    [Fact]
    public void BoundingBox_ContainsEveryPointWithinRadius()
    {
        const double lat = -34.6;
        const double lng = -58.4;
        const double radius = 10;
        var box = GeoDistance.BoundingBox(lat, lng, radius);

        // Puntos a exactamente 10 km en cuatro direcciones (aprox.) deben quedar dentro del rectángulo.
        double dLat = radius / 111.19;
        double dLng = radius / (111.19 * Math.Cos(lat * Math.PI / 180));

        Assert.True(box.MinLat <= (decimal)(lat - dLat) && box.MaxLat >= (decimal)(lat + dLat));
        Assert.True(box.MinLng <= (decimal)(lng - dLng) && box.MaxLng >= (decimal)(lng + dLng));
    }

    [Fact]
    public void BoundingBox_NearAntimeridian_OmitsLongitudeBounds()
    {
        var box = GeoDistance.BoundingBox(0, 179.95, 50);

        Assert.Null(box.MinLng);
        Assert.Null(box.MaxLng);
    }

    [Fact]
    public void BoundingBox_NearPole_OmitsLongitudeBounds()
    {
        var box = GeoDistance.BoundingBox(89.9, 10, 50);

        Assert.Null(box.MinLng);
        Assert.Equal(90m, box.MaxLat);
    }

    private sealed class CapturingReadService : IPublicBranchMapReadService
    {
        public PublicBranchMapFilter? Filter { get; private set; }

        public Task<PagedResponse<PublicBranchMapItemResponse>> ListAsync(
            PublicBranchMapFilter filter, CancellationToken cancellationToken)
        {
            Filter = filter;
            return Task.FromResult(new PagedResponse<PublicBranchMapItemResponse>(
                [], filter.Page, filter.PageSize, 0));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
