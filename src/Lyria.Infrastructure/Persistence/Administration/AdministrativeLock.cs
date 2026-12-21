using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Modo del bloqueo de coordinación. Las operaciones que otorgan o reducen privilegios usan
/// <see cref="Exclusive"/>; el registro móvil usa <see cref="Shared"/> para no serializar
/// registros entre sí y solo esperar a una operación administrativa en curso.
/// </summary>
internal enum AdministrativeLockMode
{
    Exclusive,
    Shared
}

/// <summary>
/// El bloqueo no pudo obtenerse. <see cref="IsBusy"/> distingue la espera agotada o el deadlock
/// (transitorios: se responde "ocupado") de un fallo de infraestructura (500).
/// </summary>
internal sealed class AdministrativeLockException : Exception
{
    public AdministrativeLockException(bool isBusy, int returnCode)
        : base("No se obtuvo el bloqueo de coordinación administrativa.")
    {
        IsBusy = isBusy;
        ReturnCode = returnCode;
    }

    public AdministrativeLockException()
        : base("No se obtuvo el bloqueo de coordinación administrativa.")
    {
    }

    public AdministrativeLockException(string message)
        : base(message)
    {
    }

    public AdministrativeLockException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public bool IsBusy { get; }

    public int ReturnCode { get; }
}

/// <summary>
/// Opciones de la coordinación administrativa. No se leen de <c>appsettings.json</c> por
/// defecto: el valor predeterminado aplica salvo que se defina
/// <c>AdministrativeCoordination:LockTimeoutMilliseconds</c>.
/// </summary>
internal sealed class AdministrativeCoordinationOptions
{
    public const string TimeoutKey = "AdministrativeCoordination:LockTimeoutMilliseconds";
    public const int DefaultLockTimeoutMilliseconds = 5000;
    public const int MinLockTimeoutMilliseconds = 100;
    public const int MaxLockTimeoutMilliseconds = 60_000;

    /// <summary>Espera máxima del bloqueo. Siempre finita: nunca se usa -1 (infinito).</summary>
    public int LockTimeoutMilliseconds { get; init; } = DefaultLockTimeoutMilliseconds;

    public static AdministrativeCoordinationOptions FromValue(string? configuredValue)
    {
        if (string.IsNullOrWhiteSpace(configuredValue))
        {
            return new AdministrativeCoordinationOptions();
        }

        if (!int.TryParse(configuredValue, out int milliseconds)
            || milliseconds is < MinLockTimeoutMilliseconds or > MaxLockTimeoutMilliseconds)
        {
            throw new InvalidOperationException(
                $"'{TimeoutKey}' debe ser un entero entre {MinLockTimeoutMilliseconds} y {MaxLockTimeoutMilliseconds}.");
        }

        return new AdministrativeCoordinationOptions { LockTimeoutMilliseconds = milliseconds };
    }
}

/// <summary>
/// Bloqueo de aplicación común a todas las operaciones que pueden invalidar las guardas.
/// </summary>
internal interface IAdministrativeLock
{
    /// <summary>
    /// Adquiere el bloqueo dentro de la transacción actual del contexto. Se libera al terminar
    /// la transacción (commit o rollback).
    /// </summary>
    Task AcquireAsync(DbContext context, AdministrativeLockMode mode, CancellationToken cancellationToken);
}

/// <summary>
/// Implementación para SQL Server con <c>sp_getapplock</c>: propietario <c>Transaction</c>,
/// recurso fijo, espera finita. SQLite no tiene equivalente: las pruebas relacionales usan un
/// doble, y esta clase solo se valida contra SQL Server real con autorización independiente.
/// </summary>
internal sealed class SqlServerAdministrativeLock(AdministrativeCoordinationOptions options)
    : IAdministrativeLock
{
    /// <summary>Recurso único y estable compartido por todos los escritores.</summary>
    public const string ResourceName = "Lyria.AdminCapacity";

    private const string CommandText =
        "DECLARE @Result int; " +
        "EXEC @Result = sp_getapplock " +
        "@Resource = @ResourceName, @LockMode = @Mode, @LockOwner = 'Transaction', @LockTimeout = @Timeout; " +
        "SELECT @Result;";

    public async Task AcquireAsync(
        DbContext context,
        AdministrativeLockMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.Database.IsSqlServer())
        {
            // Falla cerrada: sin sp_getapplock no hay coordinación que garantizar.
            throw new AdministrativeLockException(
                "El bloqueo administrativo solo está disponible en SQL Server.");
        }

        IDbContextTransaction transaction = context.Database.CurrentTransaction
            ?? throw new AdministrativeLockException(
                "El bloqueo administrativo exige una transacción explícita.");

        await AcquireAsync(
            context.Database.GetDbConnection(),
            transaction.GetDbTransaction(),
            mode,
            cancellationToken);
    }

    /// <summary>
    /// Ejecuta <c>sp_getapplock</c> sobre la conexión y la transacción indicadas. Es interno para
    /// poder comprobar el comando y la interpretación de los códigos sin SQL Server.
    /// </summary>
    internal async Task AcquireAsync(
        DbConnection connection,
        DbTransaction transaction,
        AdministrativeLockMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        await using DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = CommandText;
        command.CommandType = CommandType.Text;

        AddParameter(command, "@ResourceName", DbType.String, ResourceName);
        AddParameter(command, "@Mode", DbType.String, mode == AdministrativeLockMode.Shared ? "Shared" : "Exclusive");
        AddParameter(command, "@Timeout", DbType.Int32, options.LockTimeoutMilliseconds);

        object? scalar = await command.ExecuteScalarAsync(cancellationToken);

        Interpret(scalar is null or DBNull ? -999 : Convert.ToInt32(scalar, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Códigos de <c>sp_getapplock</c>: 0 concedido; 1 concedido tras esperar; -1 tiempo agotado;
    /// -2 cancelado; -3 elegido víctima de deadlock; -999 error de parámetro u otro.
    /// </summary>
    internal static void Interpret(int returnCode)
    {
        switch (returnCode)
        {
            case 0:
            case 1:
                return;

            case -1:
            case -3:
                throw new AdministrativeLockException(isBusy: true, returnCode);

            default:
                throw new AdministrativeLockException(isBusy: false, returnCode);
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
}
