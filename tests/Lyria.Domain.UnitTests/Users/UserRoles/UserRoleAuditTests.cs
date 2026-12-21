using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Xunit;

namespace Lyria.Domain.UnitTests.Users.UserRoles;

public sealed class UserRoleAuditTests
{
    private static readonly DateTime AssignedAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private static UserRole Assign(
        UserRoleOrigin? origin = null,
        UserId? grantedByUserId = null) =>
        UserRole.Assign(
            UserRoleId.New(),
            UserId.New(),
            RoleId.New(),
            ScopeType.Global,
            null,
            null,
            AssignedAtUtc,
            origin,
            grantedByUserId);

    [Fact]
    public void Assign_WithoutAuditData_LeavesEveryAuditValueUnknown()
    {
        UserRole userRole = Assign();

        Assert.Null(userRole.Origin);
        Assert.Null(userRole.GrantedByUserId);
        Assert.Null(userRole.EndedByUserId);
    }

    [Fact]
    public void Assign_FromRegistration_RecordsTheOriginWithoutAnAuthor()
    {
        UserRole userRole = Assign(UserRoleOrigin.Registration);

        Assert.Equal(UserRoleOrigin.Registration, userRole.Origin);
        Assert.Null(userRole.GrantedByUserId);
    }

    [Fact]
    public void Assign_FromProvisioning_RecordsTheOriginWithoutAnAuthor()
    {
        UserRole userRole = Assign(UserRoleOrigin.Provisioning);

        Assert.Equal(UserRoleOrigin.Provisioning, userRole.Origin);
        Assert.Null(userRole.GrantedByUserId);
    }

    [Fact]
    public void Assign_Administrative_RecordsOriginAndAuthor()
    {
        var administrator = UserId.New();

        UserRole userRole = Assign(UserRoleOrigin.Administrative, administrator);

        Assert.Equal(UserRoleOrigin.Administrative, userRole.Origin);
        Assert.Equal(administrator, userRole.GrantedByUserId);
    }

    [Fact]
    public void Assign_Administrative_AllowsAnUnknownAuthor()
    {
        UserRole userRole = Assign(UserRoleOrigin.Administrative);

        Assert.Equal(UserRoleOrigin.Administrative, userRole.Origin);
        Assert.Null(userRole.GrantedByUserId);
    }

    [Theory]
    [InlineData(UserRoleOrigin.Registration)]
    [InlineData(UserRoleOrigin.Provisioning)]
    public void Assign_WithAnAuthor_WhenTheOriginHasNoActor_Throws(UserRoleOrigin origin)
    {
        Assert.Throws<UserRoleException>(() => Assign(origin, UserId.New()));
    }

    [Fact]
    public void Assign_WithAnAuthor_AndUnknownOrigin_Throws()
    {
        Assert.Throws<UserRoleException>(() => Assign(null, UserId.New()));
    }

    [Fact]
    public void Assign_WithEmptyAuthor_Throws()
    {
        Assert.Throws<UserRoleException>(() =>
            Assign(UserRoleOrigin.Administrative, new UserId(Guid.Empty)));
    }

    [Fact]
    public void Assign_WithUndefinedOrigin_Throws()
    {
        Assert.Throws<UserRoleException>(() => Assign((UserRoleOrigin)99));
    }

    [Fact]
    public void Finalize_RecordsWhoEndedTheAssignment()
    {
        UserRole userRole = Assign();
        var endedBy = UserId.New();

        userRole.Finalize(AssignedAtUtc.AddDays(1), endedBy);

        Assert.Equal(endedBy, userRole.EndedByUserId);
        Assert.Equal(AssignedAtUtc.AddDays(1), userRole.EndedAtUtc);
        Assert.False(userRole.IsActive);
    }

    [Fact]
    public void Finalize_WithoutAuthor_LeavesTheAuthorUnknown()
    {
        UserRole userRole = Assign();

        userRole.Finalize(AssignedAtUtc.AddDays(1));

        Assert.Null(userRole.EndedByUserId);
    }

    [Fact]
    public void Finalize_WithEmptyAuthor_ThrowsAndDoesNotFinalize()
    {
        UserRole userRole = Assign();

        Assert.Throws<UserRoleException>(() =>
            userRole.Finalize(AssignedAtUtc.AddDays(1), new UserId(Guid.Empty)));

        Assert.Null(userRole.EndedAtUtc);
        Assert.True(userRole.IsActive);
    }

    [Fact]
    public void Finalize_WhenAlreadyFinalized_KeepsTheOriginalAuthor()
    {
        UserRole userRole = Assign();
        var firstAuthor = UserId.New();
        userRole.Finalize(AssignedAtUtc.AddDays(1), firstAuthor);

        Assert.Throws<UserRoleException>(() =>
            userRole.Finalize(AssignedAtUtc.AddDays(2), UserId.New()));

        Assert.Equal(firstAuthor, userRole.EndedByUserId);
        Assert.Equal(AssignedAtUtc.AddDays(1), userRole.EndedAtUtc);
    }

    [Fact]
    public void Activate_AfterFinalize_Throws()
    {
        UserRole userRole = Assign();
        userRole.Finalize(AssignedAtUtc.AddDays(1));

        Assert.Throws<UserRoleException>(() => userRole.Activate());

        Assert.False(userRole.IsActive);
        Assert.NotNull(userRole.EndedAtUtc);
    }

    [Fact]
    public void Activate_AfterDeactivateWithoutFinalize_StillWorks()
    {
        UserRole userRole = Assign();
        userRole.Deactivate();

        userRole.Activate();

        Assert.True(userRole.IsActive);
        Assert.Null(userRole.EndedAtUtc);
    }
}
