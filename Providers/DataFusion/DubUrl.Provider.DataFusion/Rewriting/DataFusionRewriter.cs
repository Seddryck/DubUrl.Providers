using System.Data.Common;
using DubUrl.Parsing;
using DubUrl.Rewriting;

namespace DubUrl.Provider.DataFusion.Rewriting;

internal sealed class DataFusionRewriter(DbConnectionStringBuilder builder) : IConnectionStringRewriter
{
    public string ConnectionString => builder.ConnectionString;

    public IReadOnlyDictionary<string, object> Execute(ConnectionUri url)
    {
        if (url.Host.Length != 0 || url.Port > 0 || url.HasUsername || url.HasPassword
            || url.Segments.Count != 0 || url.Options.Count != 0)
            throw new NotSupportedException("Embedded DataFusion uses datafusion:// without a host, path, credentials, or options.");

        return new Dictionary<string, object>();
    }
}
