using Lyria.Domain.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Authorization;

public sealed class PermissionConfigurationTests : IDisposable
{
    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Table_ShouldBeNamedPermisos()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(Permission))!;

        Assert.Equal("Permisos", entityType.GetTableName());
    }

    [Fact]
    public void PrimaryKey_ShouldBePermisoId_WithoutGeneratedValues()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(Permission))!;

        Assert.Equal("PK_Permisos", entityType.FindPrimaryKey()!.GetName());

        IProperty idProperty = entityType.FindProperty(nameof(Permission.Id))!;
        Assert.Equal("PermisoId", idProperty.GetColumnName());
        Assert.Equal(ValueGenerated.Never, idProperty.ValueGenerated);
    }

    [Fact]
    public void Code_ShouldBeRequiredVarchar100WithAUniqueIndex()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(Permission))!;
        IProperty code = entityType.FindProperty(nameof(Permission.Code))!;

        Assert.Equal("Codigo", code.GetColumnName());
        Assert.Equal(100, code.GetMaxLength());
        Assert.False(code.IsNullable);
        Assert.False(code.IsUnicode());

        IIndex index = Assert.Single(
            entityType.GetIndexes(), i => i.GetDatabaseName() == "UX_Permisos_Codigo");
        Assert.True(index.IsUnique);
        Assert.Equal([code], index.Properties);
    }

    [Fact]
    public void AuditColumns_FollowAdr022()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(Permission))!;
        IProperty createdAt = entityType.FindProperty(nameof(Permission.CreatedAtUtc))!;
        IProperty updatedAt = entityType.FindProperty(nameof(Permission.UpdatedAtUtc))!;

        Assert.Equal("FechaCreacion", createdAt.GetColumnName());
        Assert.False(createdAt.IsNullable);
        Assert.Equal("FechaActualizacion", updatedAt.GetColumnName());
        Assert.True(updatedAt.IsNullable);
    }

    [Fact]
    public async Task Seed_ContainsExactlyTheStoredCatalogPermissions()
    {
        await using var context = _fixture.CreateContext();

        List<Permission> seeded = await context.Set<Permission>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            PermissionCatalog.Stored.Select(d => (d.Id!.Value.Value, d.Code)).Order(),
            seeded.Select(p => (p.Id.Value, p.Code)).Order());
    }

    [Fact]
    public async Task Seed_DoesNotStoreTheBasePermissions()
    {
        await using var context = _fixture.CreateContext();

        string[] codes = await context.Set<Permission>()
            .AsNoTracking()
            .Select(p => p.Code)
            .ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(PermissionCodes.ProfilesReadOwn, codes);
        Assert.DoesNotContain(PermissionCodes.ProfilesUpdateOwn, codes);
        Assert.DoesNotContain(PermissionCodes.ProfilesManageDietaryNeeds, codes);
    }

    [Fact]
    public async Task Seed_UsesTheFixedCatalogCreationDate()
    {
        await using var context = _fixture.CreateContext();

        DateTime[] dates = await context.Set<Permission>()
            .AsNoTracking()
            .Select(p => p.CreatedAtUtc)
            .Distinct()
            .ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal([PermissionCatalog.SeededAtUtc], dates);
    }

    [Fact]
    public async Task Insert_WithADuplicateCode_IsRejected()
    {
        await using var context = _fixture.CreateContext();

        context.Set<Permission>().Add(
            Permission.Create(PermissionId.New(), PermissionCodes.AdminManageUsers));

        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Insert_OfANewCode_IsStampedByTheAuditInformation()
    {
        var permissionId = PermissionId.New();

        await using (var context = _fixture.CreateContext())
        {
            context.Set<Permission>().Add(Permission.Create(permissionId, "test:custom-action"));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var context = _fixture.CreateContext())
        {
            Permission stored = await context.Set<Permission>()
                .AsNoTracking()
                .SingleAsync(p => p.Id == permissionId, TestContext.Current.CancellationToken);

            Assert.NotEqual(default, stored.CreatedAtUtc);
            Assert.Null(stored.UpdatedAtUtc);
        }
    }
}
