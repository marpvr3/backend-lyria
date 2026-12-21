using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Bloqueo por sede que serializa los cambios de la galería de imágenes (imagen principal y tamaño).
/// </summary>
/// <remarks>
/// Usa <c>sp_getapplock</c> con propietario de sesión: no exige una transacción explícita, y la
/// conexión se mantiene abierta hasta liberar el bloqueo. SQL Server libera además los bloqueos de
/// sesión al restablecer la conexión, así que un fallo del proceso no los deja retenidos.
/// SQLite (pruebas) tiene un único escritor, por lo que allí no se necesita coordinación.
/// Este bloqueo es el único mecanismo que garantiza una sola imagen principal por sede: no existe un
/// índice único en la base porque el cambio de principal (desmarcar la anterior y marcar la nueva en un
/// único SaveChanges) lo violaría de forma transitoria.
/// </remarks>
internal static class BranchGalleryLock
{
    public const string ResourcePrefix = "Lyria.BranchGallery:";

    public const string AcquireCommandText =
        "DECLARE @Result int; " +
        "EXEC @Result = sp_getapplock " +
        "@Resource = @ResourceName, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @Timeout; " +
        "SELECT @Result;";

    public const string ReleaseCommandText =
        "EXEC sp_releaseapplock @Resource = @ResourceName, @LockOwner = 'Session';";

    /// <summary>Espera finita, igual que la coordinación administrativa.</summary>
    public const int DefaultTimeoutMilliseconds = AdministrativeCoordinationOptions.DefaultLockTimeoutMilliseconds;

    public static string ResourceName(Guid branchId) =>
        ResourcePrefix + branchId.ToString("N", CultureInfo.InvariantCulture);

    /// <returns>El bloqueo adquirido, o <c>null</c> si otra operación lo retuvo más allá de la espera.</returns>
    public static async Task<IAsyncDisposable?> TryAcquireAsync(
        DbContext context,
        Guid branchId,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.Database.IsSqlServer())
        {
            return NoLock.Instance;
        }

        bool openedHere = false;

        if (context.Database.GetDbConnection().State != ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
            openedHere = true;
        }

        try
        {
            DbConnection connection = context.Database.GetDbConnection();
            string resource = ResourceName(branchId);

            await using DbCommand command = connection.CreateCommand();
            command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = AcquireCommandText;
            command.CommandType = CommandType.Text;
            AddParameter(command, "@ResourceName", DbType.String, resource);
            AddParameter(command, "@Timeout", DbType.Int32, timeoutMilliseconds);

            object? scalar = await command.ExecuteScalarAsync(cancellationToken);

            SqlServerAdministrativeLock.Interpret(
                scalar is null or DBNull ? -999 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture));

            return new Held(context, resource, openedHere);
        }
        catch (AdministrativeLockException exception) when (exception.IsBusy)
        {
            if (openedHere)
            {
                await context.Database.CloseConnectionAsync();
            }

            return null;
        }
        catch
        {
            if (openedHere)
            {
                await context.Database.CloseConnectionAsync();
            }

            throw;
        }
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class NoLock : IAsyncDisposable
    {
        public static readonly NoLock Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Held(DbContext context, string resource, bool closeConnection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using DbCommand command = context.Database.GetDbConnection().CreateCommand();
                command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
                command.CommandText = ReleaseCommandText;
                command.CommandType = CommandType.Text;
                AddParameter(command, "@ResourceName", DbType.String, resource);

                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is DbException or InvalidOperationException)
            {
                // Si la liberación falla, SQL Server la libera al cerrar o restablecer la conexión.
            }
            finally
            {
                if (closeConnection)
                {
                    await context.Database.CloseConnectionAsync();
                }
            }
        }
    }
}
