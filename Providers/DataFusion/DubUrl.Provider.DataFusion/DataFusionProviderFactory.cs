using System.Data.Common;
using DataFusionSharp.Data;
using DubUrl.Provider.DataFusion.Connectivity;

namespace DubUrl.Provider.DataFusion;

/// <summary>Creates connections to an embedded Apache DataFusion session.</summary>
public sealed class DataFusionProviderFactory : DbProviderFactory
{
    internal const string InvariantName = "DubUrl.Provider.DataFusion";

    public static readonly DataFusionProviderFactory Instance = new();

    private DataFusionProviderFactory() { }

    public override DbConnection CreateConnection() => new DataFusionConnection();
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new();
    public override DbCommand CreateCommand() => new DataFusionCommand();
    public override DbParameter CreateParameter() => new DataFusionSharpParameter();
}
