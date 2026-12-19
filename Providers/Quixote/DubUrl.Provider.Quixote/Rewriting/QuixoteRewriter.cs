using System.Data.Common;
using System.Globalization;
using DubUrl.Parsing;
using DubUrl.Rewriting;

namespace DubUrl.Provider.Quixote.Rewriting;

internal sealed class QuixoteRewriter(DbConnectionStringBuilder builder) : IConnectionStringRewriter
{
    public string ConnectionString => builder.ConnectionString;

    public IReadOnlyDictionary<string, object> Execute(ConnectionUri url)
    {
        if (url.Host.Length != 0 || url.Port > 0 || url.HasUsername || url.HasPassword
            || url.Segments.Any(segment => segment.Length != 0))
            throw new ArgumentException("Quixote ADBC uses an embedded in-memory database; specify no host, credentials, port or path.");

        var options = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["uri"] = "quixote://" };
        foreach (var (name, value) in url.Options)
        {
            var key = name.ToLowerInvariant();
            if (key is not ("quixote.cpu_threads" or "quixote.io_threads" or "quixote.memory_limit" or "quixote.query_memory_limit"))
                throw new ArgumentException($"Unsupported Quixote ADBC option '{name}'.");
            if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0)
                throw new ArgumentException($"Quixote ADBC option '{name}' requires a positive integer.");
            options.Add(key, number.ToString(CultureInfo.InvariantCulture));
        }

        builder.Clear();
        foreach (var (name, value) in options)
            builder.Add(name, value);
        return options;
    }
}
