using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using DataFusionSharp.Data;

namespace DubUrl.Provider.DataFusion.Connectivity;

// Expose the DubUrl connection to ADO.NET callers and delegate execution to the session adapter.
internal sealed class DataFusionCommand : DbCommand
{
    private readonly DataFusionSharpCommand command = new();
    private DataFusionConnection? connection;

    [AllowNull]
    public override string CommandText { get => command.CommandText; set => command.CommandText = value; }
    public override int CommandTimeout { get => command.CommandTimeout; set => command.CommandTimeout = value; }
    public override CommandType CommandType { get => command.CommandType; set => command.CommandType = value; }
    public override bool DesignTimeVisible { get => command.DesignTimeVisible; set => command.DesignTimeVisible = value; }
    public override UpdateRowSource UpdatedRowSource { get => command.UpdatedRowSource; set => command.UpdatedRowSource = value; }

    protected override DbConnection? DbConnection
    {
        get => connection;
        set => connection = (DataFusionConnection?)value;
    }

    protected override DbParameterCollection DbParameterCollection => command.Parameters;
    protected override DbTransaction? DbTransaction { get => command.Transaction; set => command.Transaction = value; }
    protected override DbParameter CreateDbParameter() => command.CreateParameter();

    public override void Cancel() => command.Cancel();
    public override void Prepare() => command.Prepare();
    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Parameters.Count > 0)
            return await Bind().ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        // Arrow .NET 22 and 23 reject zero-field structs during schema import.
        // DataFusion DDL returns this shape. Run that plan without importing its result.
        using var frame = await GetConnection().GetOpenContext().SqlAsync(CommandText, cancellationToken).ConfigureAwait(false);
        try
        {
            _ = frame.GetSchema();
        }
        catch (ArgumentNullException error) when (error.ParamName == "fields")
        {
            _ = await frame.ToStringAsync(cancellationToken).ConfigureAwait(false);
            return -1;
        }

        using var stream = await frame.ExecuteStreamAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var batch in stream.WithCancellation(cancellationToken).ConfigureAwait(false))
            batch.Dispose();
        return -1;
    }

    public override object? ExecuteScalar() => Bind().ExecuteScalar();
    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken) => Bind().ExecuteScalarAsync(cancellationToken);
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => Bind().ExecuteReader(behavior);
    protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        => Bind().ExecuteReaderAsync(behavior, cancellationToken);

    private DataFusionSharpCommand Bind()
    {
        command.Connection = GetConnection().GetOpenConnection();
        return command;
    }

    private DataFusionConnection GetConnection()
        => connection ?? throw new InvalidOperationException("The DataFusion command has no connection.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            command.Dispose();

        base.Dispose(disposing);
    }
}
