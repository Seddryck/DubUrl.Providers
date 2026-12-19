using DubUrl.Adbc;

namespace DubUrl.Provider.Quixote.Adbc;

/// <summary>Creates connections and sessions through an installed Quixote native ADBC driver.</summary>
public sealed class QuixoteAdbcFactory : AdbcProviderFactory
{
    public static readonly QuixoteAdbcFactory Instance = new();

    private QuixoteAdbcFactory()
        : base(new AdbcDriverDiscovery("quixote",
            ["quixote_adbc.dll"], ["libquixote_adbc.so"], ["libquixote_adbc.dylib"],
            "AdbcDriverInit", typeof(QuixoteAdbcFactory).Assembly).Load) { }
}
