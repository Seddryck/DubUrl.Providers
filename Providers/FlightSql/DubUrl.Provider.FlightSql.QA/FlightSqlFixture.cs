using NUnit.Framework;

namespace DubUrl.Provider.FlightSql.QA;

internal static class FlightSqlFixture
{
    internal static string Password => Environment.GetEnvironmentVariable("FLIGHTSQL_QA_PASSWORD")
        ?? throw new InvalidOperationException("The generated QA password is missing.");
    internal static string CaFile => Path.Combine(Environment.GetEnvironmentVariable("FLIGHTSQL_QA_CERT_DIR")
        ?? throw new InvalidOperationException("The fixture certificate directory is missing."), "ca.pem");

    internal static void Require()
    {
        if (Environment.GetEnvironmentVariable("DUBURL_FLIGHTSQL_QA") != "1")
            Assert.Ignore("Run infrastructure/run-qa.ps1 to provision GizmoSQL.");
    }

    internal static string Url(bool tls, bool explicitDriver = true, string? password = null,
        string host = "localhost", bool credentials = true, bool trustCa = true)
    {
        var scheme = explicitDriver ? "adbc+flightsql+apache-go" : "adbc+flightsql";
        var auth = credentials ? $"duburl_qa:{Uri.EscapeDataString(password ?? Password)}@" : "";
        return tls
            ? $"{scheme}+tls://{auth}{host}:39138" + (trustCa ? $"?ca={Uri.EscapeDataString(CaFile)}" : "")
            : $"{scheme}://{auth}{host}:39137?transport=tcp";
    }
}
