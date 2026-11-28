using DubUrl.Querying.Dialects;

namespace DubUrl.Provider.Shared;

internal sealed class ProviderTableSqlRenderer : TableSqlRenderer
{
    public const string LimitOne = "SELECT 1 FROM {0} LIMIT 1";
    public const string FetchOne = "SELECT 1 FROM {0} FETCH FIRST 1 ROW ONLY";
    public const string TopAll = "SELECT TOP 1 * FROM {0}";

    public string? HasRowsQuery { get; init; }

    public override string RenderHasRows(string table)
        => HasRowsQuery is null ? base.RenderHasRows(table) : Format(HasRowsQuery, table);

    private static string Format(string template, string table)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, template, table);

    public Func<Exception, bool>? MissingTable { get; init; }

    public override bool IsMissingTable(Exception error) => MissingTable?.Invoke(error) == true;
}
