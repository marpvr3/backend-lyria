using System.Data;
using System.Data.Common;
using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Pruebas SIMULADAS del bloqueo: comprueban el comando, los parámetros, la transacción y la
/// interpretación de los códigos con un ADO.NET en memoria. NO demuestran que
/// <c>sp_getapplock</c> serialice operaciones: eso exige SQL Server real y está pendiente.
/// </summary>
public sealed class SqlServerAdministrativeLockTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SqlServerAdministrativeLock CreateLock(int timeout = 5000) =>
        new(new AdministrativeCoordinationOptions { LockTimeoutMilliseconds = timeout });

    private static async Task<(FakeAdoConnection Connection, FakeAdoTransaction Transaction)> AcquireAsync(
        object? scalar,
        AdministrativeLockMode mode = AdministrativeLockMode.Exclusive,
        int timeout = 5000)
    {
        var connection = new FakeAdoConnection { ScalarResult = scalar };
        var transaction = new FakeAdoTransaction(connection);

        await CreateLock(timeout).AcquireAsync(connection, transaction, mode, Token);

        return (connection, transaction);
    }

    private static object? Parameter(FakeAdoConnection connection, string name) =>
        connection.LastCommand!.Parameters[name].Value;

    [Fact]
    public async Task TheCommand_UsesSpGetAppLock_WithAnExclusiveTransactionOwnedLockOnAFixedResource()
    {
        (FakeAdoConnection connection, FakeAdoTransaction transaction) = await AcquireAsync(0);

        FakeAdoCommand command = connection.LastCommand!;
        Assert.Contains("sp_getapplock", command.CommandText, StringComparison.Ordinal);
        Assert.Contains("@LockOwner = 'Transaction'", command.CommandText, StringComparison.Ordinal);
        Assert.DoesNotContain("'Session'", command.CommandText, StringComparison.Ordinal);
        Assert.Equal("Lyria.AdminCapacity", Parameter(connection, "@ResourceName"));
        Assert.Equal("Exclusive", Parameter(connection, "@Mode"));
        Assert.Same(transaction, command.UsedTransaction);
        Assert.Equal(CommandType.Text, command.CommandType);
    }

    [Fact]
    public async Task TheSharedMode_IsUsedForRegistrations()
    {
        (FakeAdoConnection connection, _) = await AcquireAsync(0, AdministrativeLockMode.Shared);

        Assert.Equal("Shared", Parameter(connection, "@Mode"));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task TheTimeout_IsFinite_AndTakenFromTheOptions(int timeout)
    {
        (FakeAdoConnection connection, _) = await AcquireAsync(0, timeout: timeout);

        Assert.Equal(timeout, Parameter(connection, "@Timeout"));
    }

    [Fact]
    public void TheDefaultTimeout_IsFinite_AndNeverInfinite()
    {
        var options = new AdministrativeCoordinationOptions();

        Assert.InRange(
            options.LockTimeoutMilliseconds,
            AdministrativeCoordinationOptions.MinLockTimeoutMilliseconds,
            AdministrativeCoordinationOptions.MaxLockTimeoutMilliseconds);
        Assert.NotEqual(-1, options.LockTimeoutMilliseconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AnAbsentTimeoutSetting_UsesTheDefault(string? value)
    {
        Assert.Equal(
            AdministrativeCoordinationOptions.DefaultLockTimeoutMilliseconds,
            AdministrativeCoordinationOptions.FromValue(value).LockTimeoutMilliseconds);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("60001")]
    [InlineData("abc")]
    public void AnInvalidTimeoutSetting_FailsClosed_ItIsNeverInfinite(string value)
    {
        Assert.Throws<InvalidOperationException>(() => AdministrativeCoordinationOptions.FromValue(value));
    }

    [Fact]
    public void AValidTimeoutSetting_IsRead()
    {
        Assert.Equal(1500, AdministrativeCoordinationOptions.FromValue("1500").LockTimeoutMilliseconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ReturnCodes_0And1_MeanTheLockWasGranted(int code)
    {
        await AcquireAsync(code);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-3)]
    public async Task ReturnCodes_Timeout_AndDeadlockVictim_AreBusy_NotAnInfrastructureFailure(int code)
    {
        AdministrativeLockException exception =
            await Assert.ThrowsAsync<AdministrativeLockException>(() => AcquireAsync(code));

        Assert.True(exception.IsBusy);
        Assert.Equal(code, exception.ReturnCode);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-999)]
    [InlineData(2)]
    [InlineData(-42)]
    public async Task ReturnCodes_CancelledParameterErrorOrUnknown_AreInfrastructureFailures(int code)
    {
        AdministrativeLockException exception =
            await Assert.ThrowsAsync<AdministrativeLockException>(() => AcquireAsync(code));

        Assert.False(exception.IsBusy);
    }

    [Fact]
    public async Task AMissingResult_FailsClosed()
    {
        AdministrativeLockException exception =
            await Assert.ThrowsAsync<AdministrativeLockException>(() => AcquireAsync(null));

        Assert.False(exception.IsBusy);
        Assert.Equal(-999, exception.ReturnCode);
    }

    [Fact]
    public async Task ACancelledToken_PropagatesCancellation_InsteadOfBeingReportedAsBusy()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var connection = new FakeAdoConnection { ScalarResult = 0 };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateLock().AcquireAsync(
            connection, new FakeAdoTransaction(connection), AdministrativeLockMode.Exclusive, cancelled.Token));
    }

    [Fact]
    public async Task AnExecutionFailure_Propagates_AndIsNeverTurnedIntoAGrantedLock()
    {
        var connection = new FakeAdoConnection { ExecutionFailure = new InvalidOperationException("sql") };
        var transaction = new FakeAdoTransaction(connection);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateLock().AcquireAsync(connection, transaction, AdministrativeLockMode.Exclusive, Token));
    }

    [Fact]
    public async Task OutsideSqlServer_TheLockFailsClosed_ItNeverPretendsToCoordinate()
    {
        using var fixture = new SqliteFixture();
        await using var context = fixture.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(Token);

        AdministrativeLockException exception = await Assert.ThrowsAsync<AdministrativeLockException>(
            () => CreateLock().AcquireAsync(context, AdministrativeLockMode.Exclusive, Token));

        Assert.False(exception.IsBusy);
    }

    [Fact]
    public void TheResourceName_IsStable_AndWithinTheSqlServerLimit()
    {
        Assert.Equal("Lyria.AdminCapacity", SqlServerAdministrativeLock.ResourceName);
        Assert.True(SqlServerAdministrativeLock.ResourceName.Length <= 255);
    }

    [Fact]
    public void TheFakeConnection_IsADbConnection()
    {
        DbConnection connection = new FakeAdoConnection();

        Assert.Equal(ConnectionState.Open, connection.State);
    }
}
