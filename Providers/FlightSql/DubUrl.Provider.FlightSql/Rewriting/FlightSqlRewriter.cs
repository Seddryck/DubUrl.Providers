using System.Data.Common;
using System.Globalization;
using DubUrl.Parsing;
using DubUrl.Rewriting;

namespace DubUrl.Provider.FlightSql.Rewriting;

internal sealed class FlightSqlRewriter(DbConnectionStringBuilder builder) : IConnectionStringRewriter
{
    private const string RootCerts = "adbc.flight.sql.client_option.tls_root_certs";
    private const string SkipVerification = "adbc.flight.sql.client_option.tls_skip_verify";
    private const string Authorization = "adbc.flight.sql.authorization_header";
    internal const string ConnectionTimeout = "adbc.flight.sql.rpc.timeout_seconds.connect";

    public string ConnectionString => builder.ConnectionString;

    public IReadOnlyDictionary<string, object> Execute(ConnectionUri url)
    {
        if (string.IsNullOrWhiteSpace(url.Host) || url.Port <= 0 ||
            url.Segments.Any(segment => segment.Length != 0))
            throw new ArgumentException("Flight SQL requires a host and explicit port, with no database path.");

        var transport = url.Options.GetValueOrDefault("transport", "tls").ToLowerInvariant();
        if (transport is not ("tls" or "tcp"))
            throw new ArgumentException("Flight SQL transport must be tls or tcp.");

        var endpoint = new UriBuilder($"grpc+{transport}", url.Host, url.Port).Uri.GetLeftPart(UriPartial.Authority);
        var options = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["uri"] = endpoint };
        if (url.HasUsername) options.Add("username", url.Username);
        if (url.HasPassword) options.Add("password", url.Password);

        foreach (var (name, value) in url.Options)
        {
            switch (name.ToLowerInvariant())
            {
                case "transport":
                    break;
                case "pooling" when value.Equals("false", StringComparison.OrdinalIgnoreCase):
                    break; // ADBC does not implement connection pooling.
                case "ca":
                    if (transport != "tls") throw new ArgumentException("A CA file requires TLS.");
                    if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Specify a PEM CA file.");
                    options.Add(RootCerts, File.ReadAllText(value));
                    break;
                case Authorization:
                    if (url.HasUsername || url.HasPassword)
                        throw new ArgumentException("Choose username/password credentials or an authorization header.");
                    options.Add(Authorization, value);
                    break;
                case ConnectionTimeout:
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                        || !double.IsFinite(seconds) || seconds <= 0)
                        throw new ArgumentException("Flight SQL connection timeout must be a positive number of seconds.");
                    options.Add(ConnectionTimeout, seconds.ToString(CultureInfo.InvariantCulture));
                    break;
                default:
                    throw new ArgumentException($"Unsupported Flight SQL option '{name}'.");
            }
        }

        builder.Clear();
        foreach (var (name, value) in options)
            builder.Add(name, value);
        return options;
    }

    internal static void RequireVerifiedTls(DbConnectionStringBuilder settings, ConnectionEncryption encryption)
    {
        if (!settings.TryGetValue("uri", out var value) || new Uri((string)value).Scheme != "grpc+tls")
            throw new NotSupportedException("Required Flight SQL TLS conflicts with the selected plaintext transport.");
        settings[SkipVerification] = "false";
        if (encryption.CaPath is { } path)
        {
            var certificate = File.ReadAllText(path);
            if (settings.TryGetValue(RootCerts, out var existing) && !Equals(existing, certificate))
                throw new ArgumentException("Conflicting Flight SQL CA certificates.");
            settings[RootCerts] = certificate;
        }
    }
}
