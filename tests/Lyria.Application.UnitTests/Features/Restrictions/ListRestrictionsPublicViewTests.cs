using Lyria.Application.Abstractions.Security;
using Lyria.Application.Features.Restrictions;
using Lyria.Application.Features.Restrictions.List;
using Lyria.Application.UnitTests.Fakes;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Restrictions;

/// <summary>
/// GET /api/v1/restrictions sigue siendo público (lo consume el registro antes de autenticarse), pero
/// el servidor limita lo que un llamador sin <c>admin:manage-catalogs</c> Global puede obtener.
/// </summary>
public sealed class ListRestrictionsPublicViewTests
{
    private readonly FakeRestrictionReadService _readService = new();

    public ListRestrictionsPublicViewTests()
    {
        _readService.Seed(new RestrictionResponse(Guid.NewGuid(), "Vegano", null, true, DateTime.UtcNow, null));
        _readService.Seed(new RestrictionResponse(Guid.NewGuid(), "Sin TACC", null, true, DateTime.UtcNow, null));
        _readService.Seed(new RestrictionResponse(Guid.NewGuid(), "Retirada", "Ya no se usa", false, DateTime.UtcNow, null));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ListRestrictionsQueryHandler Handler(FixedPermissionEvaluator evaluator) => new(_readService, evaluator);

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated)]
    [InlineData(AuthorizationOutcome.Denied)]
    public async Task APublicCaller_NeverReceivesInactiveRestrictions_WhateverTheFilter(AuthorizationOutcome outcome)
    {
        ListRestrictionsQueryHandler handler = Handler(new FixedPermissionEvaluator(outcome));

        var withoutFilter = await handler.Handle(new ListRestrictionsQuery(null, null), Token);
        var asked = await handler.Handle(new ListRestrictionsQuery(null, true), Token);

        Assert.Equal(2, withoutFilter.TotalItems);
        Assert.All(withoutFilter.Items, item => Assert.True(item.IsActive));
        Assert.Equal(2, asked.TotalItems);
    }

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated)]
    [InlineData(AuthorizationOutcome.Denied)]
    public async Task APublicCaller_AskingForInactiveOnes_GetsAnEmptyPage(AuthorizationOutcome outcome)
    {
        var page = await Handler(new FixedPermissionEvaluator(outcome))
            .Handle(new ListRestrictionsQuery(null, false, 2, 5), Token);

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalItems);
        Assert.Equal(2, page.Page);
        Assert.Equal(5, page.PageSize);
    }

    [Fact]
    public async Task APublicCaller_CannotReachInactiveRestrictions_ThroughTheSearch()
    {
        var page = await Handler(new FixedPermissionEvaluator(AuthorizationOutcome.Unauthenticated))
            .Handle(new ListRestrictionsQuery("Retirada", null), Token);

        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task ACatalogAdministrator_StillSeesEverything()
    {
        var all = await Handler(new FixedPermissionEvaluator(AuthorizationOutcome.Allowed))
            .Handle(new ListRestrictionsQuery(null, null), Token);
        var inactive = await Handler(new FixedPermissionEvaluator(AuthorizationOutcome.Allowed))
            .Handle(new ListRestrictionsQuery(null, false), Token);

        Assert.Equal(3, all.TotalItems);
        Assert.Equal(1, inactive.TotalItems);
    }

    [Fact]
    public async Task AnEvaluatorFailure_FailsClosed_TowardsThePublicView_NeverTheAdministrativeOne()
    {
        var evaluator = new FixedPermissionEvaluator(AuthorizationOutcome.Allowed)
        {
            Failure = new InvalidOperationException("Server=interno;Password=secreto")
        };

        var all = await Handler(evaluator).Handle(new ListRestrictionsQuery(null, null), Token);
        var inactive = await Handler(evaluator).Handle(new ListRestrictionsQuery(null, false), Token);

        Assert.Equal(2, all.TotalItems);
        Assert.Empty(inactive.Items);
    }
}
