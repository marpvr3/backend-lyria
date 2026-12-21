using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Application.Features.Roles.SetActiveStatus;
using Lyria.Application.Features.UserRoles.Assign;
using Lyria.Application.Features.UserRoles.Finalize;
using Lyria.Application.Features.UserRoles.SetActiveStatus;
using Lyria.Application.Features.Users.ChangeStatus;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Xunit;
using ApplicationErrors = Lyria.Application.Common.Authorization.AuthorizationErrors;

namespace Lyria.Application.UnitTests.Features.Authorization;

/// <summary>
/// Los cinco manejadores administrativos solo escriben mediante <c>IAdministrativeWriter</c>: pasan
/// el actor autenticado, devuelven lo que el escritor decide y no escriben si no hay identidad.
/// </summary>
public sealed class AdministrativeHandlersTests
{
    private readonly FakeUserRepository _users = new();
    private readonly FakeRoleRepository _roles = new();
    private readonly FakeUserRoleRepository _userRoles = new();
    private readonly UserId _actor = UserId.New();

    private FakeAdministrativeWriter Writer() => new(_users, _roles, _userRoles, TimeProvider.System);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryHandler_PassesTheAuthenticatedActor_ToTheWriter()
    {
        FakeAdministrativeWriter writer = Writer();
        var current = new FakeCurrentUser { UserId = _actor };
        var target = UserId.New();

        await new ChangeUserStatusCommandHandler(writer, current).Handle(new ChangeUserStatusCommand(target.Value, "Suspended"), Token);
        await new SetRoleActiveStatusCommandHandler(writer, current).Handle(new SetRoleActiveStatusCommand(Guid.NewGuid(), false), Token);
        await new SetUserRoleActiveStatusCommandHandler(writer, current).Handle(new SetUserRoleActiveStatusCommand(target.Value, Guid.NewGuid(), true), Token);
        await new FinalizeUserRoleCommandHandler(writer, current).Handle(new FinalizeUserRoleCommand(target.Value, Guid.NewGuid()), Token);

        Assert.Equal(4, writer.Calls.Count);
        Assert.All(writer.Calls, call => Assert.Equal(_actor, call.Actor));
    }

    [Fact]
    public async Task WithoutAnIdentity_NoHandlerWrites_AndAllAnswerNotAuthenticated()
    {
        FakeAdministrativeWriter writer = Writer();
        var current = new FakeCurrentUser();

        Result[] results =
        [
            await new ChangeUserStatusCommandHandler(writer, current).Handle(new ChangeUserStatusCommand(Guid.NewGuid(), "Suspended"), Token),
            await new SetRoleActiveStatusCommandHandler(writer, current).Handle(new SetRoleActiveStatusCommand(Guid.NewGuid(), false), Token),
            await new SetUserRoleActiveStatusCommandHandler(writer, current).Handle(new SetUserRoleActiveStatusCommand(Guid.NewGuid(), Guid.NewGuid(), true), Token),
            await new FinalizeUserRoleCommandHandler(writer, current).Handle(new FinalizeUserRoleCommand(Guid.NewGuid(), Guid.NewGuid()), Token),
            await new AssignRoleToUserCommandHandler(
                _users, _roles, new FakeEstablishmentReadService(), new FakeEstablishmentBranchReadService(), writer, current)
                .Handle(new AssignRoleToUserCommand(Guid.NewGuid(), Guid.NewGuid(), "Global", null, null), Token)
        ];

        Assert.Empty(writer.Calls);
        Assert.All(results, result =>
        {
            Assert.True(result.IsFailure);
            Assert.Equal(AuthenticationErrors.NotAuthenticated().Code, result.Error.Code);
        });
    }

    [Fact]
    public async Task AGuardRejection_IsReturnedUntouched_AndNothingIsChanged()
    {
        FakeAdministrativeWriter writer = Writer();
        writer.Rejection = ApplicationErrors.LastAdministrator();
        var current = new FakeCurrentUser { UserId = _actor };
        var userId = UserId.New();
        _users.Seed(User.Create(userId, "Ana", "Mora", "ana@example.com", "hash", null, null, null));

        Result result = await new ChangeUserStatusCommandHandler(writer, current)
            .Handle(new ChangeUserStatusCommand(userId.Value, "Active"), Token);

        Assert.Equal("Authorization.LastAdministrator", result.Error.Code);
        Assert.Equal(UserStatus.Unverified, (await _users.GetByIdAsync(userId, Token))!.Status);
    }

    [Fact]
    public async Task AnInvalidStatus_IsRejectedBeforeReachingTheWriter()
    {
        FakeAdministrativeWriter writer = Writer();

        Result result = await new ChangeUserStatusCommandHandler(writer, new FakeCurrentUser { UserId = _actor })
            .Handle(new ChangeUserStatusCommand(Guid.NewGuid(), "NoExiste"), Token);

        Assert.True(result.IsFailure);
        Assert.Empty(writer.Calls);
    }

    [Fact]
    public async Task AssignRole_ValidatesTheInputFirst_AndThenDelegatesTheWrite()
    {
        FakeAdministrativeWriter writer = Writer();
        var userId = UserId.New();
        var roleId = RoleId.New();
        _users.Seed(User.Create(userId, "Ana", "Mora", "ana@example.com", "hash", null, null, null));
        _roles.Seed(Role.Create(roleId, "Rol", null));
        var handler = new AssignRoleToUserCommandHandler(
            _users, _roles, new FakeEstablishmentReadService(), new FakeEstablishmentBranchReadService(),
            writer, new FakeCurrentUser { UserId = _actor });

        Result<UserRoleId> invalidScope = await handler.Handle(
            new AssignRoleToUserCommand(userId.Value, roleId.Value, "Inexistente", null, null), Token);
        Result<UserRoleId> valid = await handler.Handle(
            new AssignRoleToUserCommand(userId.Value, roleId.Value, "Global", null, null), Token);

        Assert.True(invalidScope.IsFailure);
        Assert.True(valid.IsSuccess);
        Assert.Equal([(nameof(IAdministrativeWriterProbe.AssignRoleAsync), _actor)], writer.Calls);
    }

    private static class IAdministrativeWriterProbe
    {
        public static Task AssignRoleAsync() => Task.CompletedTask;
    }
}
