using DubUrl.Querying.Dialects;

namespace DubUrl.Provider.Shared;

internal sealed class ProviderTableSqlRenderer : TableSqlRenderer
{
    public Func<Exception, bool>? MissingTable { get; init; }

    public override bool IsMissingTable(Exception error) => MissingTable?.Invoke(error) == true;
}
