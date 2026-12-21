using DubUrl.Locating.AdbcDriver;
using DubUrl.Provider.FlightSql.Mapping;
using DubUrl.Provider.FlightSql.Metadata;

namespace DubUrl.Provider.FlightSql.Drivers.Discovery;

[AdbcDriver<FlightSqlAdbcMapper, FlightSqlDatabase>]
public sealed class FlightSqlAdbcDriver { }
