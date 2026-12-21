using Lyria.Application.Common.Results;
using Lyria.Application.Features.UserRoles.Assign;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Xunit;

namespace Lyria.Application.UnitTests.Features.UserRoles;

public sealed class AssignRoleToUserOriginTests
{
    private readonly FakeUserRoleRepository _userRoleRepository = new();
    private readonly FakeUserRepository _userRepository = new();
    private readonly FakeRoleRepository _roleRepository = new();

    [Fact]
    public async Task Handle_RecordsTheAdministrativeOrigin_AndTheAuthenticatedActorAsGranter()
    {
        var actor = UserId.New();
        var userId = UserId.New();
        _userRepository.Seed(User.Create(
            userId, "Juan", "Pérez", "juan@example.com", "hash123", null, null, null));

        var roleId = RoleId.New();
        _roleRepository.Seed(Role.Create(roleId, "Administrador", null));

        var handler = new AssignRoleToUserCommandHandler(
            _userRepository,
            _roleRepository,
            new FakeEstablishmentReadService(),
            new FakeEstablishmentBranchReadService(),
            new FakeAdministrativeWriter(_userRepository, _roleRepository, _userRoleRepository, TimeProvider.System),
            new FakeCurrentUser { UserId = actor });

        Result<UserRoleId> result = await handler.Handle(
            new AssignRoleToUserCommand(userId.Value, roleId.Value, "Global", null, null),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        UserRole userRole = Assert.Single(_userRoleRepository.Added);
        Assert.Equal(UserRoleOrigin.Administrative, userRole.Origin);

        // Desde la entrega 6 el actor autenticado consta como quien otorga la asignación.
        Assert.Equal(actor, userRole.GrantedByUserId);
    }
}
