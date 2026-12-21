using System.Data.Common;
using DubUrl.Mapping;
using DubUrl.Provider.FlightSql.Connectivity;
using DubUrl.Provider.FlightSql.Rewriting;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;

namespace DubUrl.Provider.FlightSql.Mapping;

[WrapperMapper<AdbcConnectivity, PositionalParametrizer>("DubUrl.Provider.FlightSql.Adbc")]
[FlightSqlConnectionConfiguration]
public sealed class FlightSqlAdbcMapper : BaseMapper
{
    public FlightSqlAdbcMapper(DbConnectionStringBuilder builder, IDialect dialect, IParametrizer parametrizer)
        : base(new FlightSqlRewriter(builder), dialect, parametrizer) { }
}

[AttributeUsage(AttributeTargets.Class)]
internal sealed class FlightSqlConnectionConfigurationAttribute : ProviderCapabilityAttribute
{
    public override object CreateCapability() => new ConnectionConfigurationCapability(connectionTimeout: FlightSqlRewriter.ConnectionTimeout)
    {
        Tls = "FlightSql",
        ConfigureTls = FlightSqlRewriter.RequireVerifiedTls
    };
}
