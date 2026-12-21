using DubUrl.Locating;
using DubUrl.Mapping;

namespace DubUrl.Provider.FlightSql.Connectivity;

[WrapperConnectivity("ADBC", ["adbc"])]
public sealed class AdbcConnectivity : IWrapperConnectivity
{
    public string Alias => "adbc";

    public IEnumerable<string> DefineAliases(WrapperConnectivityAttribute connectivity, DatabaseAttribute database, LocatorAttribute locator)
        => connectivity.Aliases.SelectMany(first => database.Aliases.SelectMany(second =>
            new[] { $"{first}+{second}", $"{first}+{second}+apache-go" }));
}
