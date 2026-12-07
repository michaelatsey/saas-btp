using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// <c>GET /api/v1/operator</c> when reading the settings fails other than by their absence (#393): the
/// endpoint answers 500 with no body (ADR-ARCH-040 decision 1) and logs the failure at Error by the type
/// names of the exception and its inner ones, never its message nor the exception itself. The answers
/// with the settings configured or unset are the identity host's tests (<c>OperatorEndpointTests</c>).
/// </summary>
public sealed class ReadOperatorEndpointTests
{
    private const string Category = "SaasBtp.Identity.Features.Operator.Read.ReadOperatorEndpoint";

    private const string SecretMessage = "message that never reaches a log";

    [Fact]
    public async Task AFailingSettingsSourceIsAnswered500WithNoBodyAndLoggedByItsClassOnly()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var logs = new CapturingLoggerProvider();

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(logs);
        builder.Services.AddRouting();
        builder.Services.AddSingleton<IMessageSettingsSource, FailingSettingsSource>();
        builder.Services.AddFeatures();

        await using var app = builder.Build();
        app.MapGroup("/api/v1").MapFeatures();
        await app.StartAsync(cancellationToken);

        using var client = app.GetTestClient();
        using var response = await client.GetAsync(new Uri("/api/v1/operator", UriKind.Relative), cancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(cancellationToken));

        var failure = Assert.Single(logs.Entries, entry => entry.Category == Category);
        Assert.Equal(LogLevel.Error, failure.Level);
        Assert.Contains("InvalidOperationException <- FormatException", failure.Message, StringComparison.Ordinal);
        Assert.Null(failure.Exception);
        Assert.DoesNotContain(SecretMessage, failure.AllText, StringComparison.Ordinal);

        await app.StopAsync(cancellationToken);
    }

    /// <summary>A source whose reading throws, its exception and the inner one each carrying a message.</summary>
    private sealed class FailingSettingsSource : IMessageSettingsSource
    {
        public MessageSettings? Settings =>
            throw new InvalidOperationException(SecretMessage, new FormatException(SecretMessage));
    }
}
