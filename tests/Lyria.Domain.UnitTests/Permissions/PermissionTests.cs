using Lyria.Domain.Permissions;
using Xunit;

namespace Lyria.Domain.UnitTests.Permissions;

public sealed class PermissionTests
{
    [Fact]
    public void Create_WithValidCode_CreatesPermission()
    {
        var id = PermissionId.New();

        var permission = Permission.Create(id, "admin:manage-users");

        Assert.Equal(id, permission.Id);
        Assert.Equal("admin:manage-users", permission.Code);
    }

    [Fact]
    public void Create_TrimsTheCode()
    {
        var permission = Permission.Create(PermissionId.New(), "  branches:update  ");

        Assert.Equal("branches:update", permission.Code);
    }

    [Fact]
    public void Create_WithEmptyId_Throws()
    {
        Assert.Throws<PermissionException>(() =>
            Permission.Create(new PermissionId(Guid.Empty), "admin:manage-users"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithoutCode_Throws(string? code)
    {
        Assert.Throws<PermissionException>(() =>
            Permission.Create(PermissionId.New(), code!));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("admin:")]
    [InlineData(":manage-users")]
    [InlineData("admin.manage-users")]
    [InlineData("Admin:manage-users")]
    [InlineData("admin:manage_users")]
    [InlineData("admin:manage-users:extra")]
    [InlineData("admin:manage users")]
    [InlineData("admin:-manage")]
    [InlineData("admin:manage-")]
    public void Create_WithInvalidFormat_Throws(string code)
    {
        Assert.Throws<PermissionException>(() =>
            Permission.Create(PermissionId.New(), code));
    }

    [Fact]
    public void Create_WithCodeLongerThanTheMaximum_Throws()
    {
        string code = new string('a', Permission.CodeMaxLength) + ":x";

        Assert.Throws<PermissionException>(() =>
            Permission.Create(PermissionId.New(), code));
    }

    [Fact]
    public void Create_WithCodeAtTheMaximumLength_Succeeds()
    {
        string code = new string('a', Permission.CodeMaxLength - 2) + ":x";

        var permission = Permission.Create(PermissionId.New(), code);

        Assert.Equal(Permission.CodeMaxLength, permission.Code.Length);
    }

    [Fact]
    public void PermissionId_New_GeneratesDistinctNonEmptyIdentifiers()
    {
        var first = PermissionId.New();
        var second = PermissionId.New();

        Assert.NotEqual(Guid.Empty, first.Value);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void SetAuditDates_AssignsTheValues()
    {
        var permission = Permission.Create(PermissionId.New(), "admin:manage-users");
        var createdAt = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        var updatedAt = createdAt.AddDays(1);

        permission.SetCreatedAtUtc(createdAt);
        permission.SetUpdatedAtUtc(updatedAt);

        Assert.Equal(createdAt, permission.CreatedAtUtc);
        Assert.Equal(updatedAt, permission.UpdatedAtUtc);
    }
}
