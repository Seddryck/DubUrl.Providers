using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using DubUrl.Authentication;
using DubUrl.Authentication.SqlServer;
using Microsoft.Data.SqlClient;
using Moq;
using NUnit.Framework;

namespace DubUrl.Providers.Testing.Authentication;

public class FileTokenSourceTests
{
    private const string Token = "test-only-token-marker";
    private DirectoryInfo directory = null!;
    private string TokenPath => Path.Combine(directory.FullName, "token.json");

    [SetUp]
    public void CreateDirectory() => directory = Directory.CreateTempSubdirectory();

    [TearDown]
    public void DeleteDirectory() => directory.Delete(recursive: true);

    [Test]
    public async Task CallbackReadsAtomicallyReplacedFileAndPreservesExpiry()
    {
        using var connection = CreateConnection(TokenPath);
        var callback = connection.AccessTokenCallback!;

        var expiresOn = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        await WriteTokenAsync(TokenPath, Token, expiresOn.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        var first = await callback(null!, CancellationToken.None);

        var rotatedExpiry = expiresOn.AddHours(1).AddMilliseconds(123).ToOffset(TimeSpan.FromHours(2));
        var replacement = TokenPath + ".next";
        await WriteTokenAsync(replacement, Token + "-rotated", rotatedExpiry.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        File.Move(replacement, TokenPath, overwrite: true);
        var second = await callback(null!, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.AccessToken, Is.EqualTo(Token));
            Assert.That(first.ExpiresOn.EqualsExact(expiresOn), Is.True);
            Assert.That(second.AccessToken, Is.EqualTo(Token + "-rotated"));
            Assert.That(second.ExpiresOn.EqualsExact(rotatedExpiry), Is.True);
        });
    }

    [TestCase("")]
    [TestCase(Token)]
    [TestCase("{\"access_token\":\"" + Token + "\",")]
    [TestCase("\"" + Token + "\"")]
    [TestCase("{\"access_token\":\"" + Token + "\"}")]
    [TestCase("{\"access_token\":\"" + Token + "\",\"expires_on\":2147483647}")]
    [TestCase("{\"access_token\":\"" + Token + "\",\"expires_on\":\"2030-01-01T12:00:00\"}")]
    [TestCase("{\"access_token\":\"" + Token + "\",\"expires_on\":\"2030-01-01T12:00Z\"}")]
    [TestCase("{\"access_token\":\"" + Token + "\",\"expires_on\":\"2030-01-01T12:00:00.Z\"}")]
    [TestCase("{\"access_token\":\"" + Token + "\",\"expires_on\":\"2030-01-01T12:00:00+02\"}")]
    [TestCase("{\"access_token\":\"" + Token + "\",\"expires_on\":\"" + Token + "\"}")]
    [TestCase("{\"access_token\":\"\\uD800" + Token + "\",\"expires_on\":\"2030-01-01T12:00:00Z\"}")]
    public async Task RejectsMalformedFilesWithoutRevealingContents(string json)
    {
        await File.WriteAllTextAsync(TokenPath, json);

        await AssertSafeFailureAsync(TokenPath, "expires_on");
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task RejectsEmptyTokens(string token)
    {
        await WriteTokenAsync(TokenPath, token, DateTimeOffset.UtcNow.AddHours(1).ToString("O"));

        await AssertSafeFailureAsync(TokenPath, "non-empty access_token");
    }

    [Test]
    public async Task RejectsExpiredCredentials()
    {
        await WriteTokenAsync(TokenPath, Token, DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"));

        await AssertSafeFailureAsync(TokenPath, "replace it with a fresh token");
    }

    [Test]
    public Task ReportsMissingFile()
        => AssertSafeFailureAsync(TokenPath, "check its configured location");

    [Test]
    public Task ReportsUnreadableFile()
        => AssertSafeFailureAsync(directory.FullName, "check permissions");

    [Test]
    public async Task StrategyRetainsSafeRemediationAfterSqlClientWrapsCallbackFailure()
    {
        const BindingFlags instanceMembers = BindingFlags.Instance | BindingFlags.NonPublic;
        using var sql = CreateConnection(TokenPath);
        var callbackError = await Assert.CatchAsync<SqlAuthenticationProviderException>(
            async () => await sql.AccessTokenCallback!(null!, CancellationToken.None));

        // Use the driver's authentication error translation without connecting to a server.
        var options = typeof(SqlConnection).GetProperty("ConnectionOptions", instanceMembers)!.GetValue(sql);
        var createSqlException = typeof(SqlConnection).Assembly.GetType("Microsoft.Data.Common.ADP", throwOnError: true)!
            .GetMethod("CreateSqlException", BindingFlags.Static | BindingFlags.NonPublic)!;
        var nativeError = (SqlException)createSqlException.Invoke(null, [callbackError, options, null, ""])!;
        var connection = new Mock<DbConnection>();
        connection.Setup(db => db.Open()).Throws(nativeError);
        connection.Setup(db => db.OpenAsync(CancellationToken.None)).ThrowsAsync(nativeError);

        var strategy = SqlServerAuthentication.TokenCallback(new FileTokenSource(TokenPath));
        var synchronous = Assert.Throws<ConnectionAuthenticationException>(() => strategy.OpenConnection(connection.Object));
        var asynchronous = await Assert.ThrowsAsync<ConnectionAuthenticationException>(
            async () => await strategy.OpenConnectionAsync(connection.Object));

        foreach (var error in new[] { synchronous!, asynchronous! })
        {
            Assert.That(error.Code, Is.EqualTo(AuthenticationDiagnosticCodes.MissingCredentials));
            Assert.That(error.InnerException, Is.Null);
            Assert.That(error.Data[FileTokenSource.FailureDetailKey] as string, Does.Contain("check its configured location").IgnoreCase);
        }
    }

    [Test]
    public async Task CallbackHonorsCancellationBeforeReading()
    {
        using var connection = CreateConnection(TokenPath);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var error = await Assert.CatchAsync<OperationCanceledException>(
            async () => await connection.AccessTokenCallback!(null!, cancellation.Token));
        Assert.That(error!.CancellationToken, Is.EqualTo(cancellation.Token));
    }

    private static Task WriteTokenAsync(string path, string token, string expiry)
        => File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { access_token = token, expires_on = expiry }));

    private static async Task AssertSafeFailureAsync(string path, string detail)
    {
        using var connection = CreateConnection(path);
        var error = await Assert.CatchAsync<SqlAuthenticationProviderException>(
            async () => await connection.AccessTokenCallback!(null!, CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(error!.ShouldRetry, Is.False);
            Assert.That(error.InnerException, Is.Null);
            Assert.That(error.ToString(), Does.Not.Contain(Token));
            Assert.That(error.Message, Does.Contain(detail).IgnoreCase);
        });
    }

    private static SqlConnection CreateConnection(string path)
    {
        var connection = new SqlConnection("Server=localhost;Database=app");
        SqlServerAuthentication.TokenCallback(new FileTokenSource(path)).Configure(connection,
            new AuthenticationContext("Microsoft.Data.SqlClient", "mssql", "localhost", null, "app", null));
        return connection;
    }
}
