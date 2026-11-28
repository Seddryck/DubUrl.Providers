using System.Globalization;
using DubUrl.Querying.Dialects;

namespace DubUrl.Provider.Shared;

internal sealed class ProviderTableSqlRenderer : TableSqlRenderer
{
    public const string LimitOne = "SELECT 1 FROM {0} LIMIT 1";
    public const string FetchOne = "SELECT 1 FROM {0} FETCH FIRST 1 ROW ONLY";
    public const string TopAll = "SELECT TOP 1 * FROM {0}";
    public const string CountAll = "SELECT COUNT(*) FROM {0}";
    public const string CountBig = "SELECT COUNT_BIG(*) FROM {0}";
    public const string TruncateTable = "TRUNCATE TABLE {0}";

    public string? HasRowsQuery { get; init; }
    public string? CountRowsQuery { get; init; }
    public string? TruncateQuery { get; init; }
    public Func<Exception, bool>? MissingTable { get; init; }

    public override string RenderHasRows(string table)
        => HasRowsQuery is null ? base.RenderHasRows(table) : Format(HasRowsQuery, table);

    public override string RenderCountRows(string table)
        => CountRowsQuery is null ? base.RenderCountRows(table) : Format(CountRowsQuery, table);

    public override string RenderTruncate(string table)
        => TruncateQuery is null ? base.RenderTruncate(table) : Format(TruncateQuery, table);

    public override bool IsMissingTable(Exception error) => MissingTable?.Invoke(error) == true;

    private static string Format(string template, string table)
        => string.Format(CultureInfo.InvariantCulture, template, table);
}
