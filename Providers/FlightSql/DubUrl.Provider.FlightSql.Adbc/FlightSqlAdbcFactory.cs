using System.Runtime.InteropServices;
using Apache.Arrow.Adbc;
using DubUrl.Adbc;

namespace DubUrl.Provider.FlightSql.Adbc;

/// <summary>Creates connections and sessions through Apache's Go Flight SQL ADBC driver.</summary>
public sealed class FlightSqlAdbcFactory : AdbcProviderFactory
{
    public static readonly FlightSqlAdbcFactory Instance = new();

    // A Go shared library executes runtime code for the life of the process.
    // Keep the packaged module loaded while individual ADBC driver objects are disposed.
    // See DubUrl #1942 for moving this lifetime handling into shared discovery.
    private static readonly Lazy<nint> NativeModule = new(() =>
    {
        var name = OperatingSystem.IsWindows() ? "libadbc_driver_flightsql.dll"
            : OperatingSystem.IsMacOS() ? "libadbc_driver_flightsql.dylib" : "libadbc_driver_flightsql.so";
        return NativeLibrary.TryLoad(name, typeof(FlightSqlAdbcFactory).Assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out var handle)
            ? handle : 0;
    });

    private FlightSqlAdbcFactory() : base(Load) { }

    private static AdbcDriver Load()
    {
        _ = NativeModule.Value;
        return new AdbcDriverDiscovery("flightsql",
            ["libadbc_driver_flightsql.dll"], ["libadbc_driver_flightsql.so"],
            ["libadbc_driver_flightsql.dylib"], "AdbcDriverFlightsqlInit",
            typeof(FlightSqlAdbcFactory).Assembly).Load();
    }
}
