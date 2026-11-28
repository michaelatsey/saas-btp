using System.Net;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Reads what the identity host, run as its own process with no configuration
/// (<see cref="IsolatedHost"/>), writes to standard output: the console logger is the thing under
/// test, and a test server does not go through it (ADR-ARCH-018 decision 7).
/// </summary>
public sealed class LoggingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ARequestProducesSingleLineJsonLogEntriesCarryingTraceIdAndSpanId()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        // Not UTC: a timestamp without an offset then proves the logger was told to use UTC, on a
        // machine that is itself in UTC as much as on any other.
        using var host = await IsolatedHost.StartAsync(
            "Development", timeout.Token, new Dictionary<string, string> { ["TZ"] = "Asia/Tokyo" });
        using var client = new HttpClient { BaseAddress = host.Address };

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var requestEntry = await host.ReadUntilAsync(
            entry => IsolatedHost.ScopeValue(entry, "RequestPath") == "/health/live", timeout.Token);

        Assert.False(string.IsNullOrEmpty(IsolatedHost.ScopeValue(requestEntry, "TraceId")), "No TraceId in the log entry.");
        Assert.False(string.IsNullOrEmpty(IsolatedHost.ScopeValue(requestEntry, "SpanId")), "No SpanId in the log entry.");
        Assert.Equal(TimeSpan.Zero, requestEntry.GetProperty("Timestamp").GetDateTimeOffset().Offset);
    }
}
