using DubUrl.Mapping;
using DubUrl.Provider.FlightSql.Sql;

namespace DubUrl.Provider.FlightSql.Metadata;

[Database<FlightSqlDialect>("Apache Arrow Flight SQL", ["flightsql"], DatabaseCategory.Analytics)]
public sealed class FlightSqlDatabase : IDatabase { }
