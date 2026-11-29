using System.Data.Common;
using DataFusionSharp;
using DataFusionSharp.Data;

namespace DubUrl.Provider.DataFusion;

/// <summary>Creates connections to an embedded Apache DataFusion session.</summary>
public sealed class DataFusionProviderFactory : DbProviderFactory
{
    internal const string InvariantName = "DubUrl.Provider.DataFusion";

    public static readonly DataFusionProviderFactory Instance = new();

    private readonly Lazy<DataFusionRuntime> runtime = new(() => DataFusionRuntime.Create());

    private DataFusionProviderFactory() { }

    public override DataFusionSharpConnection CreateConnection() => runtime.Value.CreateSessionContext().AsConnection();
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new();
    public override DataFusionSharpCommand CreateCommand() => new();
    public override DbParameter CreateParameter() => new DataFusionSharpParameter();
}
