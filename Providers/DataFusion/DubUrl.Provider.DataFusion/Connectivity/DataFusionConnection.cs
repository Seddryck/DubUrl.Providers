using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using DataFusionSharp;
using DataFusionSharp.Data;

namespace DubUrl.Provider.DataFusion.Connectivity;

internal sealed class DataFusionConnection : DbConnection
{
    private (DataFusionRuntime Runtime, SessionContext Context, DataFusionSharpConnection Connection)? openedSession;
    private bool disposed;

    [AllowNull]
    public override string ConnectionString
    {
        get => string.Empty;
        set
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (State != ConnectionState.Closed)
                throw new InvalidOperationException("Close the DataFusion connection before setting its connection string.");
            if (!string.IsNullOrEmpty(value))
                throw new ArgumentException("Embedded DataFusion uses an empty connection string.", nameof(value));
        }
    }

    public override string Database => "datafusion";
    public override string DataSource => "DataFusion";
    public override string ServerVersion => GetOpenConnection().ServerVersion;
    public override ConnectionState State => openedSession?.Connection.State ?? ConnectionState.Closed;
    protected override DbProviderFactory DbProviderFactory => DataFusionProviderFactory.Instance;

    public override void Open()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (openedSession is not null)
            throw new InvalidOperationException("The DataFusion connection is already open.");

        var newRuntime = DataFusionRuntime.Create();
        SessionContext? session = null;
        try
        {
            session = newRuntime.CreateSessionContext();
            var newConnection = session.AsConnection();
            newConnection.Open();
            openedSession = (newRuntime, session, newConnection);
        }
        catch
        {
            try { session?.Dispose(); }
            finally { newRuntime.Dispose(); }
            throw;
        }

        OnStateChange(new StateChangeEventArgs(ConnectionState.Closed, ConnectionState.Open));
    }

    public override void Close()
    {
        if (openedSession is not { } session)
            return;

        openedSession = null;
        try { session.Connection.Dispose(); }
        finally { session.Runtime.Dispose(); }

        OnStateChange(new StateChangeEventArgs(ConnectionState.Open, ConnectionState.Closed));
    }

    public override void ChangeDatabase(string databaseName)
        => throw new NotSupportedException("DataFusion does not support switching databases.");

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        => throw new NotSupportedException("DataFusion does not support ADO.NET transactions.");

    protected override DbCommand CreateDbCommand()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new DataFusionCommand { Connection = this };
    }

    internal DataFusionSharpConnection GetOpenConnection() => GetOpenSession().Connection;

    internal SessionContext GetOpenContext() => GetOpenSession().Context;

    private (DataFusionRuntime Runtime, SessionContext Context, DataFusionSharpConnection Connection) GetOpenSession()
        => openedSession ?? throw new InvalidOperationException("Open the DataFusion connection before executing commands.");

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            Close();
        }

        base.Dispose(disposing);
    }
}
