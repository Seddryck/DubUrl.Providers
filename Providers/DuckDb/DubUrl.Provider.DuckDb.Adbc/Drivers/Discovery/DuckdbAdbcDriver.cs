using DubUrl.Provider.DuckDb.Metadata;
using DubUrl.Provider.DuckDb.Adbc.Mapping;
using DubUrl.Locating.AdbcDriver;

namespace DubUrl.Provider.DuckDb.Adbc.Drivers.Discovery;

[AdbcDriver<DuckdbAdbcMapper, DuckdbDatabase>]
public class DuckdbAdbcDriver { }
