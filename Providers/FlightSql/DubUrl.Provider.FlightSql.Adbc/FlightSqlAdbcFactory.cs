using DubUrl.Adbc;

namespace DubUrl.Provider.FlightSql.Adbc;

/// <summary>Creates connections and sessions through Apache's Go Flight SQL ADBC driver.</summary>
public sealed class FlightSqlAdbcFactory : AdbcProviderFactory
{
    public static readonly FlightSqlAdbcFactory Instance = new();

    private FlightSqlAdbcFactory() : base(new AdbcDriverDiscovery("flightsql",
        ["libadbc_driver_flightsql.dll"], ["libadbc_driver_flightsql.so"],
        ["libadbc_driver_flightsql.dylib"], "AdbcDriverFlightsqlInit",
        typeof(FlightSqlAdbcFactory).Assembly).Load) { }
}
