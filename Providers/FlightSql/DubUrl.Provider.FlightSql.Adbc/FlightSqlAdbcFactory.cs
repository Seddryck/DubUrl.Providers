using System.Runtime.InteropServices;
using Apache.Arrow.Adbc;
using Apache.Arrow.Adbc.C;
using DubUrl.Adbc;

namespace DubUrl.Provider.FlightSql.Adbc;

/// <summary>Creates connections and sessions through Apache's Go Flight SQL ADBC driver.</summary>
public sealed class FlightSqlAdbcFactory : AdbcProviderFactory
{
    public static readonly FlightSqlAdbcFactory Instance = new();

    private const string EntryPoint = "AdbcDriverFlightsqlInit";
    private static string LibraryName => OperatingSystem.IsWindows() ? "libadbc_driver_flightsql.dll"
        : OperatingSystem.IsMacOS() ? "libadbc_driver_flightsql.dylib" : "libadbc_driver_flightsql.so";
    private static readonly Lazy<string?> PackagedLibrary = new(FindPackagedLibrary);

    // Keep a module found through the runtime loader loaded during fallback discovery.
    // See DubUrl #1942 for moving this lifetime handling into shared discovery.
    private static readonly Lazy<nint> NativeModule = new(() =>
    {
        return NativeLibrary.TryLoad(LibraryName, typeof(FlightSqlAdbcFactory).Assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out var handle)
            ? handle : 0;
    });

    private FlightSqlAdbcFactory() : base(Load) { }

    private static AdbcDriver Load()
    {
        // The Apache importer can retain a Go shared library for process lifetime.
        // Use the known package path directly, avoiding temporary dlopen/dlclose
        // probes on every connection and preserving independent driver ownership.
        if (PackagedLibrary.Value is { } path)
            return CAdbcDriverImporter.Load(path, canUnload: false, EntryPoint);

        _ = NativeModule.Value;
        return new AdbcDriverDiscovery("flightsql",
            ["libadbc_driver_flightsql.dll"], ["libadbc_driver_flightsql.so"],
            ["libadbc_driver_flightsql.dylib"], EntryPoint,
            typeof(FlightSqlAdbcFactory).Assembly).Load();
    }

    private static string? FindPackagedLibrary()
    {
        var directories = new[] { Path.GetDirectoryName(typeof(FlightSqlAdbcFactory).Assembly.Location), AppContext.BaseDirectory };
        foreach (var directory in directories.Where(path => !string.IsNullOrEmpty(path)).Distinct())
        {
            var runtimeAsset = Path.Combine(directory!, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", LibraryName);
            if (File.Exists(runtimeAsset)) return runtimeAsset;
            var publishedAsset = Path.Combine(directory!, LibraryName);
            if (File.Exists(publishedAsset)) return publishedAsset;
        }
        return null;
    }
}
