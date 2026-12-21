using Lyria.Domain.Establishments.Branches;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence;

public sealed class BranchGalleryLockTests : IDisposable
{
    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void TheResource_IsPerBranch_AndStable()
    {
        var branch = Guid.Parse("11111111-2222-3333-4444-555555555555");

        Assert.Equal("Lyria.BranchGallery:11111111222233334444555555555555", BranchGalleryLock.ResourceName(branch));
        Assert.NotEqual(BranchGalleryLock.ResourceName(branch), BranchGalleryLock.ResourceName(Guid.NewGuid()));
    }

    [Fact]
    public void TheLockIsExclusive_SessionScoped_AndWaitsAFiniteTime()
    {
        string acquire = BranchGalleryLock.AcquireCommandText;

        Assert.Contains("sp_getapplock", acquire, StringComparison.Ordinal);
        Assert.Contains("@LockMode = 'Exclusive'", acquire, StringComparison.Ordinal);
        Assert.Contains("@LockOwner = 'Session'", acquire, StringComparison.Ordinal);
        Assert.Contains("@LockTimeout = @Timeout", acquire, StringComparison.Ordinal);
        Assert.Contains("sp_releaseapplock", BranchGalleryLock.ReleaseCommandText, StringComparison.Ordinal);
        Assert.Contains("@LockOwner = 'Session'", BranchGalleryLock.ReleaseCommandText, StringComparison.Ordinal);

        // Nunca espera indefinidamente (-1).
        Assert.InRange(BranchGalleryLock.DefaultTimeoutMilliseconds, 100, 60_000);
    }

    [Fact]
    public void TheLockResource_IsDifferentFromTheAdministrativeOne_SoUploadsNeverBlockPrivilegeChanges()
    {
        Assert.NotEqual(SqlServerAdministrativeLock.ResourceName, BranchGalleryLock.ResourceName(Guid.NewGuid()));
    }

    [Fact]
    public async Task OnSqlite_ThereIsNothingToCoordinate_AndTheLockIsAHarmlessNoOp()
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        var repository = new BranchImageRepository(context);

        await using IAsyncDisposable? gate = await repository.TryLockGalleryAsync(
            EstablishmentBranchId.New(), TestContext.Current.CancellationToken);

        Assert.NotNull(gate);
    }

    [Fact]
    public async Task TheLockReturnCodes_DistinguishBusyFromFailure()
    {
        // Código -1 de sp_getapplock (tiempo agotado) y -3 (víctima de deadlock) significan "ocupado".
        Assert.True(Assert.Throws<AdministrativeLockException>(() => SqlServerAdministrativeLock.Interpret(-1)).IsBusy);
        Assert.True(Assert.Throws<AdministrativeLockException>(() => SqlServerAdministrativeLock.Interpret(-3)).IsBusy);
        Assert.False(Assert.Throws<AdministrativeLockException>(() => SqlServerAdministrativeLock.Interpret(-999)).IsBusy);

        SqlServerAdministrativeLock.Interpret(0);
        SqlServerAdministrativeLock.Interpret(1);

        await Task.CompletedTask;
    }
}
