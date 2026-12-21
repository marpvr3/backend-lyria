#pragma warning disable CA1822, CA1062, CA2201, CA1812, CA1010, CA1002, CA1819, CS8765, CS8767
using System.Collections;
using System.Data;
using System.Data.Common;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// ADO.NET mínimo en memoria para comprobar el comando de <c>sp_getapplock</c> (texto, parámetros,
/// transacción y códigos de retorno) sin SQL Server. No ejecuta nada: solo registra.
/// </summary>
internal sealed class FakeAdoConnection : DbConnection
{
    public FakeAdoCommand? LastCommand { get; set; }

    /// <summary>Valor que devuelve el comando; <c>null</c> simula un resultado ausente.</summary>
    public object? ScalarResult { get; set; }

    /// <summary>Excepción que lanza la ejecución, por ejemplo una cancelación.</summary>
    public Exception? ExecutionFailure { get; set; }

    public override string ConnectionString { get; set; } = string.Empty;

    public override string Database => "fake";

    public override string DataSource => "fake";

    public override string ServerVersion => "0";

    public override ConnectionState State => ConnectionState.Open;

    public override void ChangeDatabase(string databaseName)
    {
    }

    public override void Close()
    {
    }

    public override void Open()
    {
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        new FakeAdoTransaction(this);

    protected override DbCommand CreateDbCommand() => new FakeAdoCommand(this);
}

internal sealed class FakeAdoTransaction(FakeAdoConnection connection) : DbTransaction
{
    public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

    protected override DbConnection DbConnection => connection;

    public override void Commit()
    {
    }

    public override void Rollback()
    {
    }
}

internal sealed class FakeAdoCommand(FakeAdoConnection connection) : DbCommand
{
    private readonly FakeAdoParameters _parameters = new();

    public override string CommandText { get; set; } = string.Empty;

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; } = connection;

    protected override DbParameterCollection DbParameterCollection => _parameters;

    protected override DbTransaction? DbTransaction { get; set; }

    public DbTransaction? UsedTransaction => DbTransaction;

    public override void Cancel()
    {
    }

    public override int ExecuteNonQuery() => throw new NotSupportedException();

    public override object? ExecuteScalar() => throw new NotSupportedException();

    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        connection.LastCommand = this;

        cancellationToken.ThrowIfCancellationRequested();

        if (connection.ExecutionFailure is not null)
        {
            throw connection.ExecutionFailure;
        }

        return Task.FromResult(connection.ScalarResult);
    }

    public override void Prepare()
    {
    }

    protected override DbParameter CreateDbParameter() => new FakeAdoParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
        throw new NotSupportedException();
}

internal sealed class FakeAdoParameter : DbParameter
{
    public override DbType DbType { get; set; }

    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;

    public override bool IsNullable { get; set; }

    public override string ParameterName { get; set; } = string.Empty;

    public override int Size { get; set; }

    public override string SourceColumn { get; set; } = string.Empty;

    public override bool SourceColumnNullMapping { get; set; }

    public override object? Value { get; set; }

    public override void ResetDbType()
    {
    }
}

internal sealed class FakeAdoParameters : DbParameterCollection
{
    private readonly List<DbParameter> _items = [];

    public override int Count => _items.Count;

    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    public override int Add(object value)
    {
        _items.Add((DbParameter)value);
        return _items.Count - 1;
    }

    public override void AddRange(Array values)
    {
        foreach (object value in values)
        {
            Add(value);
        }
    }

    public override void Clear() => _items.Clear();

    public override bool Contains(object value) => _items.Contains((DbParameter)value);

    public override bool Contains(string value) => _items.Exists(p => p.ParameterName == value);

    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);

    public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);

    public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);

    public override void Remove(object value) => _items.Remove((DbParameter)value);

    public override void RemoveAt(int index) => _items.RemoveAt(index);

    public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));

    protected override DbParameter GetParameter(int index) => _items[index];

    protected override DbParameter GetParameter(string parameterName) =>
        _items.Find(p => p.ParameterName == parameterName)!;

    protected override void SetParameter(int index, DbParameter value) => _items[index] = value;

    protected override void SetParameter(string parameterName, DbParameter value) =>
        _items[IndexOf(parameterName)] = value;
}
