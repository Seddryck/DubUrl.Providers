using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using DubUrl.Authentication;
using Microsoft.Data.SqlClient;

namespace DubUrl.Authentication.SqlServer;

/// <summary>Reads an externally acquired SQL Server access token and its expiry from a JSON file on each callback.</summary>
public sealed class FileTokenSource : ISqlServerTokenSource
{
    /// <summary>Key in <see cref="Exception.Data"/> for the safe remediation message on file credential failures.</summary>
    public const string FailureDetailKey = "DubUrl.Authentication.SqlServer.FileTokenSource";

    private const string ExpiryFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK";
    private const string FailureCodePrefix = "DubUrlFileToken.";
    private static readonly Failure MissingFile = new(nameof(MissingFile), AuthenticationDiagnosticCodes.MissingCredentials,
        "The access token file is missing. Check its configured location and that the credential writer has created it.");
    private static readonly Failure UnreadableFile = new(nameof(UnreadableFile), AuthenticationDiagnosticCodes.CredentialResolutionFailed,
        "The access token file could not be read. Check permissions and that the credential writer replaces the file atomically.");
    private static readonly Failure MalformedFile = new(nameof(MalformedFile), AuthenticationDiagnosticCodes.CredentialResolutionFailed,
        "Write a valid UTF-8 JSON object containing access_token and expires_on.");
    private static readonly Failure MissingToken = new(nameof(MissingToken), AuthenticationDiagnosticCodes.MissingCredentials,
        "Write a non-empty access_token string.");
    private static readonly Failure InvalidExpiry = new(nameof(InvalidExpiry), AuthenticationDiagnosticCodes.CredentialResolutionFailed,
        "Write expires_on as an ISO 8601 timestamp with seconds and an explicit offset (Z or ±HH:mm).");
    private static readonly Failure ExpiredToken = new(nameof(ExpiredToken), AuthenticationDiagnosticCodes.AuthenticationFailed,
        "The access token has expired. Have the credential writer replace it with a fresh token and expiry.");
    private static readonly Failure[] Failures = [MissingFile, UnreadableFile, MalformedFile, MissingToken, InvalidExpiry, ExpiredToken];
    private readonly string path;

    public FileTokenSource(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
    }

    public async ValueTask<SqlAuthenticationToken> GetTokenAsync(SqlAuthenticationParameters request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            // Allow the credential writer to atomically replace the file while this handle is open.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FileTokenException(MalformedFile);

            var accessToken = root.TryGetProperty("access_token", out var token) && token.ValueKind == JsonValueKind.String
                ? token.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(accessToken))
                throw new FileTokenException(MissingToken);

            if (!root.TryGetProperty("expires_on", out var expiry) || expiry.ValueKind != JsonValueKind.String
                || !TryParseExpiry(expiry.GetString()!, out var expiresOn))
                throw new FileTokenException(InvalidExpiry);

            if (expiresOn <= DateTimeOffset.UtcNow)
                throw new FileTokenException(ExpiredToken);

            return new(accessToken, expiresOn);
        }
        catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileTokenException(MissingFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new FileTokenException(UnreadableFile);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new FileTokenException(MalformedFile);
        }
    }

    private static bool TryParseExpiry(string value, out DateTimeOffset expiry)
    {
        var offsetStart = value.EndsWith('Z') ? value.Length - 1 : value.Length - 6;
        if (offsetStart >= 19 && value[offsetStart] is 'Z' or '+' or '-'
            && value[offsetStart - 1] != '.')
            return DateTimeOffset.TryParseExact(value, ExpiryFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out expiry);

        expiry = default;
        return false;
    }

    internal static bool TryGetAuthenticationFailure(SqlException error, [NotNullWhen(true)] out ConnectionAuthenticationException? failure)
    {
        // SqlClient projects provider exception messages into SqlError records and drops the original exception.
        foreach (SqlError sqlError in error.Errors)
        {
            if (sqlError.Number != 0 || sqlError.Procedure != nameof(SqlAuthenticationMethod.NotSpecified))
                continue;

            foreach (var known in Failures)
            {
                if (sqlError.Message != known.Message)
                    continue;

                failure = new(known.Code);
                failure.Data[FailureDetailKey] = known.Detail;
                return true;
            }
        }
        failure = null;
        return false;
    }

    internal sealed class FileTokenException(Failure failure)
        : SqlAuthenticationProviderException(SqlAuthenticationMethod.NotSpecified, failure.Id, false, 0, failure.Message);

    internal sealed record Failure(string Id, string Code, string Detail)
    {
        public string Message => FailureCodePrefix + Id + ": " + Detail;
    }
}
