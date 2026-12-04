using System.Data;
using DubUrl.Discovery;
using DubUrl.Provider.DuckDb.Discovery;
using DuckDB.NET.Data;
using NUnit.Framework;

namespace DubUrl.Provider.DuckDb.Tests.Schema;

public sealed class DuckDbAnalyticalReaderTests
{
    [TestCase(null)]
    [TestCase("semantic_views")]
    public async Task FreshConnectionRemainsUnsupportedAndAnOrdinaryViewStaysQueryable(string? extension)
    {
        await using var connection = new DuckDBConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE VIEW ordinary AS SELECT 42 AS value";
        await command.ExecuteNonQueryAsync();

        var reader = new DuckDbAnalyticalReader();
        var result = extension is null
            ? await reader.ReadAsync(connection)
            : await reader.ReadAsync(connection, new() { SemanticViewExtension = extension }, default);
        command.CommandText = "SELECT value FROM ordinary";
        var value = await command.ExecuteScalarAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Objects, Is.Empty);
            Assert.That(result.Coverage[AnalyticalFeature.SemanticViews], Is.EqualTo(AnalyticalCoverage.Unsupported));
            Assert.That(value, Is.EqualTo(42));
            Assert.That(connection.State, Is.EqualTo(ConnectionState.Open));
        });
    }
}
