using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.UserRestrictions;
using Lyria.Application.Features.UserRestrictions.GetCurrent;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Application.UnitTests.Features.UserRestrictions;

public sealed class GetCurrentUserRestrictionsTests
{
    private static readonly DateTime CreatedAtUtc =
        new(2026, 8, 2, 5, 0, 0, DateTimeKind.Utc);

    private readonly FakeCurrentUser _currentUser = new();
    private readonly FakeUserRestrictionReadService _readService = new();
    private FixedPermissionEvaluator _evaluator = new(AuthorizationOutcome.Allowed);

    private async Task<Result<IReadOnlyList<CurrentUserRestrictionResponse>>> HandleAsync(
        CancellationToken cancellationToken = default)
    {
        var handler = new GetCurrentUserRestrictionsQueryHandler(_currentUser, _evaluator, _readService);

        return await handler.Handle(new GetCurrentUserRestrictionsQuery(), cancellationToken);
    }

    private Guid SeedActiveUser(
        string fullName,
        params (Guid RestrictionId, string Name)[] restrictions)
    {
        var userId = UserId.New();
        _readService.ActiveUsers[userId.Value] = fullName;

        foreach ((Guid restrictionId, string name) in restrictions)
        {
            _readService.Seed(new UserRestrictionResponse(
                userId.Value, restrictionId, name, "High", CreatedAtUtc));
        }

        return userId.Value;
    }

    [Fact]
    public async Task Handle_ReturnsTheRestrictionsOfTheAuthenticatedUser()
    {
        Guid restrictionId = Guid.NewGuid();
        Guid userId = SeedActiveUser("Andres Perez", (restrictionId, "Sin TACC"));
        _currentUser.UserId = new UserId(userId);

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        CurrentUserRestrictionResponse item = Assert.Single(result.Value);
        Assert.Equal("Andres Perez", item.Name);
        Assert.Equal("Sin TACC", item.RestrictionName);
        Assert.Equal(restrictionId, item.RestrictionId);
    }

    [Fact]
    public async Task Handle_ReturnsEveryRestrictionOfTheUser()
    {
        Guid userId = SeedActiveUser(
            "Andres Perez",
            (Guid.NewGuid(), "Sin TACC"),
            (Guid.NewGuid(), "Vegano"));
        _currentUser.UserId = new UserId(userId);

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Value.Count);
        Assert.Contains(result.Value, r => r.RestrictionName == "Sin TACC");
        Assert.Contains(result.Value, r => r.RestrictionName == "Vegano");
    }

    [Fact]
    public async Task Handle_PropagatesTheIdentityResolvedFromTheAuthenticationContext()
    {
        Guid userId = SeedActiveUser("Andres Perez");
        _currentUser.UserId = new UserId(userId);

        await HandleAsync(TestContext.Current.CancellationToken);

        (UserId calledWith, _) = Assert.Single(_readService.ActiveUserCalls);
        Assert.Equal(userId, calledWith.Value);
    }

    [Fact]
    public async Task Handle_PropagatesTheCancellationToken()
    {
        Guid userId = SeedActiveUser("Andres Perez");
        _currentUser.UserId = new UserId(userId);

        using var source = new CancellationTokenSource();

        await HandleAsync(source.Token);

        (_, CancellationToken received) = Assert.Single(_readService.ActiveUserCalls);
        Assert.Equal(source.Token, received);
    }

    [Fact]
    public async Task Handle_ReturnsAnEmptyList_WhenTheUserHasNoRestrictions()
    {
        Guid userId = SeedActiveUser("Andres Perez");
        _currentUser.UserId = new UserId(userId);

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public async Task Handle_ReturnsAnEmptyList_WhenTheUserIsNotActiveOrDoesNotExist()
    {
        // El usuario tiene una restricción, pero el servicio de lectura no lo considera activo.
        var userId = UserId.New();
        _readService.Seed(new UserRestrictionResponse(
            userId.Value, Guid.NewGuid(), "Sin TACC", "High", CreatedAtUtc));
        _currentUser.UserId = userId;

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public async Task Handle_WithoutIdentity_ReturnsNotAuthenticatedAndDoesNotQuery()
    {
        _currentUser.UserId = null;

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsFailure);
        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Empty(_readService.ActiveUserCalls);
    }

    [Fact]
    public async Task Handle_NeverReturnsTheRestrictionsOfAnotherUser()
    {
        Guid authenticated = SeedActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));
        SeedActiveUser("Maria Lopez", (Guid.NewGuid(), "Vegano"));
        _currentUser.UserId = new UserId(authenticated);

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        CurrentUserRestrictionResponse item = Assert.Single(result.Value);
        Assert.Equal("Sin TACC", item.RestrictionName);
        Assert.Equal("Andres Perez", item.Name);
    }

    // --- Cuenta no activa (ADR-024): 401, no una lista vacía ---

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated)]
    [InlineData(AuthorizationOutcome.Denied)]
    public async Task Handle_WhenTheAccountIsNotActive_Answers401_AndNeverReadsTheRestrictions(AuthorizationOutcome outcome)
    {
        Guid userId = SeedActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));
        _currentUser.UserId = new UserId(userId);
        _evaluator = new FixedPermissionEvaluator(outcome);

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsFailure);
        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Empty(_readService.ActiveUserCalls);
    }

    [Fact]
    public async Task Handle_WhenTheEvaluatorFails_TheFailurePropagates_AndNothingIsRead()
    {
        Guid userId = SeedActiveUser("Andres Perez", (Guid.NewGuid(), "Sin TACC"));
        _currentUser.UserId = new UserId(userId);
        _evaluator = new FixedPermissionEvaluator(AuthorizationOutcome.Allowed)
        {
            Failure = new InvalidOperationException("Server=interno;Password=secreto")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(TestContext.Current.CancellationToken));

        Assert.Empty(_readService.ActiveUserCalls);
    }

    [Fact]
    public async Task Handle_AnActiveUserWithoutRestrictions_StillReceivesAnEmptyList()
    {
        Guid userId = SeedActiveUser("Andres Perez");
        _currentUser.UserId = new UserId(userId);

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await HandleAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }
}
