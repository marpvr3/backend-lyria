using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Users;
using Lyria.Application.Features.Users.GetCurrent;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Users;

public sealed class GetCurrentUserTests
{
    private readonly FakeCurrentUser _currentUser = new();
    private readonly FakeUserReadService _readService = new();
    private FixedPermissionEvaluator _evaluator = new(AuthorizationOutcome.Allowed);

    private GetCurrentUserQueryHandler CreateHandler() =>
        new(_currentUser, _evaluator, _readService);

    private async Task<Result<CurrentUserResponse>> HandleAsync() =>
        await CreateHandler().Handle(
            new GetCurrentUserQuery(), TestContext.Current.CancellationToken);

    private UserResponse SeedUser(UserId userId)
    {
        var response = new UserResponse(
            userId.Value,
            "Andres",
            "Perez",
            "andres@email.com",
            "3001234567",
            new DateOnly(1978, 12, 25),
            null,
            nameof(UserStatus.Unverified),
            false,
            null,
            new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            null);

        _readService.Seed(response);

        return response;
    }

    [Fact]
    public async Task GetCurrentUser_WithValidIdentity_ReturnsTheMinimumProfile()
    {
        var userId = UserId.New();
        SeedUser(userId);
        _currentUser.UserId = userId;

        Result<CurrentUserResponse> result = await HandleAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(userId.Value, result.Value.UserId);
        Assert.Equal("Andres", result.Value.Name);
        Assert.Equal("Perez", result.Value.LastName);
        Assert.Equal("andres@email.com", result.Value.Email);
        Assert.Equal("3001234567", result.Value.Phone);
        Assert.Equal(new DateOnly(1978, 12, 25), result.Value.BirthDate);
        Assert.Null(result.Value.PhotoUrl);
        Assert.Equal("Unverified", result.Value.Status);
        Assert.False(result.Value.IsEmailVerified);
    }

    [Fact]
    public async Task GetCurrentUser_WithoutIdentity_ReturnsNotAuthenticated()
    {
        _currentUser.UserId = null;

        Result<CurrentUserResponse> result = await HandleAsync();

        Assert.True(result.IsFailure);
        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
    }

    /// <summary>
    /// Un token válido cuyo usuario ya no existe no debe producir un 404 que permita
    /// sondear qué identificadores existen.
    /// </summary>
    [Fact]
    public async Task GetCurrentUser_WhenTheUserNoLongerExists_ReturnsNotAuthenticated()
    {
        _currentUser.UserId = UserId.New();

        Result<CurrentUserResponse> result = await HandleAsync();

        Assert.True(result.IsFailure);
        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
    }

    [Fact]
    public async Task GetCurrentUser_NeverReadsAnIdentityProvidedByTheClient()
    {
        var authenticated = UserId.New();
        var other = UserId.New();

        SeedUser(authenticated);
        SeedUser(other);

        _currentUser.UserId = authenticated;

        Result<CurrentUserResponse> result = await HandleAsync();

        // La consulta no admite parámetros: solo puede resolver la identidad autenticada.
        Assert.True(result.IsSuccess);
        Assert.Equal(authenticated.Value, result.Value.UserId);
        Assert.NotEqual(other.Value, result.Value.UserId);
    }

    // --- Cuenta no activa (ADR-024): 401 sin revelar el estado ---

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated)]
    [InlineData(AuthorizationOutcome.Denied)]
    public async Task GetCurrentUser_WhenTheAccountIsNotActive_Answers401_WithoutTheProfile(AuthorizationOutcome outcome)
    {
        var userId = UserId.New();
        SeedUser(userId);
        _currentUser.UserId = userId;
        _evaluator = new FixedPermissionEvaluator(outcome);

        Result<CurrentUserResponse> result = await HandleAsync();

        Assert.True(result.IsFailure);
        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        // El mensaje es el mismo que el de un token inválido: no distingue suspendida, eliminada ni inexistente.
        Assert.DoesNotContain("Suspended", result.Error.Description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Deleted", result.Error.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, _evaluator.Calls);
    }

    [Fact]
    public async Task GetCurrentUser_TheAccountDecision_IsTakenForTheAuthenticatedIdentityOnly()
    {
        var userId = UserId.New();
        SeedUser(userId);
        _currentUser.UserId = userId;
        var recording = new RecordingEvaluator();

        _evaluator = null!;
        var handler = new GetCurrentUserQueryHandler(_currentUser, recording, _readService);

        await handler.Handle(new GetCurrentUserQuery(), TestContext.Current.CancellationToken);

        AccessRequirement requirement = Assert.Single(recording.Requirements);
        Assert.Equal(Lyria.Domain.Permissions.PermissionCodes.ProfilesReadOwn, requirement.PermissionCode);
        Assert.Equal(AuthorizationTargetKind.Owner, requirement.Target.Kind);
        Assert.Equal(userId, requirement.Target.OwnerId);
    }

    [Fact]
    public async Task GetCurrentUser_WhenTheEvaluatorFails_TheFailurePropagates_AndNoProfileIsReturned()
    {
        var userId = UserId.New();
        SeedUser(userId);
        _currentUser.UserId = userId;
        _evaluator = new FixedPermissionEvaluator(AuthorizationOutcome.Allowed)
        {
            Failure = new InvalidOperationException("Server=interno;Password=secreto")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(HandleAsync);
    }

    [Fact]
    public async Task GetCurrentUser_WithoutIdentity_NeverConsultsTheEvaluator()
    {
        _currentUser.UserId = null;

        Result<CurrentUserResponse> result = await HandleAsync();

        Assert.True(result.IsFailure);
        Assert.Equal(0, _evaluator.Calls);
    }

    private sealed class RecordingEvaluator : IPermissionEvaluator
    {
        public List<AccessRequirement> Requirements { get; } = [];

        public ValueTask<AuthorizationOutcome> EvaluateAccessAsync(string permissionCode, CancellationToken cancellationToken) =>
            new(AuthorizationOutcome.Allowed);

        public ValueTask<AuthorizationOutcome> EvaluateAsync(AccessRequirement required, CancellationToken cancellationToken)
        {
            Requirements.Add(required);

            return new(AuthorizationOutcome.Allowed);
        }
    }
}
