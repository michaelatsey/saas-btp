using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using SaasBtp.Identity.Adapters.Delivery;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// The e-mail adapter against a local stub of Resend's endpoint: the request Resend's documentation
/// specifies (https://resend.com/docs/api-reference/emails/send-email,
/// https://resend.com/docs/api-reference/introduction, read on 2026-11-29), the body #263 renders sent
/// as <c>text</c> alone, and every failure returned as a failed send (#264, Done when 1 to 3).
/// </summary>
public sealed class ResendEmailTests
{
    [Fact]
    public async Task ANoticeIsPostedAsResendDocumentsTheRequestAndItsIdIsReturned()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var message = DeliveryBench.MessageOf("notice with the stop link");

        var result = await bench.SendAsync(DeliveryBench.Address, message);

        var request = Assert.Single(bench.Stub.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/emails", request.Path);
        Assert.StartsWith("application/json", request.Header("Content-Type"), StringComparison.Ordinal);
        Assert.Equal($"Bearer {DeliveryBench.ResendKey}", request.Header("Authorization"));
        Assert.False(string.IsNullOrWhiteSpace(request.Header("User-Agent")));

        var rendered = DeliveryBench.Renderer.Email(message);
        var email = Assert.Single(bench.Stub.Emails);
        Assert.Equal(DeliveryBench.From, email.From);
        Assert.Equal(["Awa.Kone@exemple.ci"], email.To);
        Assert.Equal(rendered.Subject, email.Subject);
        Assert.Equal(rendered.Body, email.Text);
        Assert.False(email.HasHtml);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(["from", "to", "subject", "text"], body.RootElement.EnumerateObject().Select(p => p.Name));

        Assert.True(result.IsSuccess);
        Assert.True(Guid.TryParse(result.Value.ProviderMessageId, out _));
    }

    /// <summary>
    /// An idempotency scope, when the caller gives one, is sent in Resend's <c>Idempotency-Key</c> header
    /// followed by <c>/</c> and the SHA-256, in lower-case hexadecimal, of the exact body sent: one key
    /// never carries two payloads, which Resend refuses 409 for 24 hours
    /// (https://resend.com/docs/dashboard/emails/idempotency-keys; #269 diff review, F3). A send without
    /// one, every message of the delivery port's, carries no such header.
    /// </summary>
    [Fact]
    public async Task AnIdempotencyKeyIsTheScopeAndTheDigestOfTheBodySentOnlyWhenGiven()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var email = bench.Services.GetRequiredService<ResendEmail>();
        var cancellationToken = TestContext.Current.CancellationToken;

        await email.SendAsync("operateur@saasbtp.ci", "Objet", "Texte", cancellationToken);
        await email.SendAsync("operateur@saasbtp.ci", "Objet", "Texte", "ceiling-alert/sms/2026-12-05/50", cancellationToken);
        await email.SendAsync("astreinte@saasbtp.ci", "Objet", "Texte", "ceiling-alert/sms/2026-12-05/50", cancellationToken);
        await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        var requests = bench.Stub.Requests;
        Assert.Equal(
            [null, "ceiling-alert/sms/2026-12-05/50/" + Sha256(requests[1].Body), "ceiling-alert/sms/2026-12-05/50/" + Sha256(requests[2].Body), null],
            requests.Select(request => request.Header("Idempotency-Key")));
        Assert.NotEqual(requests[1].Header("Idempotency-Key"), requests[2].Header("Idempotency-Key"));
    }

    /// <summary>
    /// A scope is 1 to 191 characters, so that with the digest the key stays within Resend's 256: an
    /// empty or longer one is refused before any request (#269 diff review).
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(192)]
    public async Task AScopeThatWouldMakeTheKeyTooLongOrEmptyIsRefusedBeforeAnyRequest(int length)
    {
        await using var bench = await DeliveryBench.StartAsync();
        var email = bench.Services.GetRequiredService<ResendEmail>();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            email.SendAsync("operateur@saasbtp.ci", "Objet", "Texte", new string('k', length), TestContext.Current.CancellationToken));

        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>The longest scope makes a key of exactly 256 characters, Resend's limit.</summary>
    [Fact]
    public async Task TheLongestScopeMakesAKeyOfResendsLimit()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var email = bench.Services.GetRequiredService<ResendEmail>();

        await email.SendAsync("operateur@saasbtp.ci", "Objet", "Texte", new string('k', 191), TestContext.Current.CancellationToken);

        Assert.Equal(256, Assert.Single(bench.Stub.Requests).Header("Idempotency-Key")!.Length);
    }

    private static string Sha256(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    /// <summary>The body reaches Resend as #263 renders it: paragraphs separated by a blank line, the stop-link sentence before the footer.</summary>
    [Fact]
    public async Task TheTextIsThePlainTextBodyUnchanged()
    {
        await using var bench = await DeliveryBench.StartAsync();

        await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("notice with the stop link"));

        var paragraphs = Assert.Single(bench.Stub.Emails).Text!.Split("\n\n");
        Assert.Equal(3, paragraphs.Length);
        Assert.Equal(MessageTexts.StopLinkSentence, paragraphs[1]);
        Assert.StartsWith("Vous recevez ce message parce que cette adresse est un contact", paragraphs[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheIdResendAnswersIsTheOneReturned()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(200, """{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794"}"""));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal("49a3999c-0ce1-4ea6-ab68-afcd6dc2e794", result.Value.ProviderMessageId);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(409)]
    [InlineData(422)]
    public async Task AnAnswerThatRefusesTheMessageIsARefusedSend(int status)
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(status, """{"statusCode":422,"name":"validation_error","message":"Invalid `to` field."}"""));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Refused, result.Error);
    }

    public static readonly TheoryData<string, StubAnswer> UnavailableAnswers = new()
    {
        { "302, not followed", new StubAnswer(302, Location: "/elsewhere") },
        { "429", new StubAnswer(429, """{"name":"daily_quota_exceeded"}""") },
        { "500", new StubAnswer(500) },
        { "aborted", new StubAnswer(0, Abort: true) },
        { "200 without an id", new StubAnswer(200, "{}") },
        { "200 with an empty id", new StubAnswer(200, """{"id":""}""") },
        { "200 not JSON", new StubAnswer(200, "ok") },
    };

    [Theory]
    [MemberData(nameof(UnavailableAnswers))]
    public async Task AnyOtherAnswerIsAnUnavailableSendAndNothingThrows(string answer, StubAnswer stubAnswer)
    {
        Assert.NotNull(answer);
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => stubAnswer);

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
        Assert.Single(bench.Stub.Requests);
    }

    /// <summary>
    /// An answer is read as bytes and parsed as UTF-8 JSON, whatever charset its <c>Content-Type</c>
    /// names: an unknown one fails no send, and throws nothing (diff review of #264, D1).
    /// </summary>
    [Fact]
    public async Task AnAnswerWithAnUnknownCharsetIsReadAsUtf8Json()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(
            200, """{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794"}""", ContentType: "application/json; charset=no-such-charset"));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal("49a3999c-0ce1-4ea6-ab68-afcd6dc2e794", result.Value.ProviderMessageId);
    }

    /// <summary>A body that does not parse, or is not of the expected shape, is the failed send of its status, on any status (D1).</summary>
    [Theory]
    [InlineData(200, "", false)]
    [InlineData(200, "[]", false)]
    [InlineData(200, """{"id":42}""", false)]
    [InlineData(422, "{", true)]
    [InlineData(422, "", true)]
    [InlineData(500, "[]", false)]
    public async Task ABodyThatDoesNotParseIsTheFailedSendOfItsStatus(int status, string body, bool refused)
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(status, body, ContentType: "application/json; charset=no-such-charset"));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(refused ? DeliveryErrors.Refused : DeliveryErrors.Unavailable, result.Error);
    }

    /// <summary>An <c>id</c> holding an unpaired surrogate escape cannot be decoded: the send is unavailable, and nothing throws (D1).</summary>
    [Fact]
    public async Task AnIdThatCannotBeDecodedIsAnUnavailableSend()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(200, """{"id":"49a3999c\uD800"}"""));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
    }

    [Fact]
    public async Task ATimeoutIsAnUnavailableSend()
    {
        await using var bench = await DeliveryBench.StartAsync(configure: Shortened);
        bench.Stub.Answer(_ => new StubAnswer(200, Delay: TimeSpan.FromSeconds(30)));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
    }

    /// <summary>The timeout covers the whole answer, its body included.</summary>
    [Fact]
    public async Task ABodyThatStallsAfterTheHeadersTimesOut()
    {
        await using var bench = await DeliveryBench.StartAsync(configure: Shortened);
        bench.Stub.Answer(_ => new StubAnswer(200, """{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794"}""", BodyDelay: TimeSpan.FromSeconds(30)));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"The send took {clock.Elapsed}.");
    }

    [Fact]
    public async Task AnOversizedAnswerIsAnUnavailableSend()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var padding = new string('x', 2 * 1024 * 1024);
        bench.Stub.Answer(_ => new StubAnswer(200, $$"""{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794","padding":"{{padding}}"}"""));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
    }

    [Fact]
    public void TheClientTimesOutAfterTenSeconds()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration(DeliveryBench.Settings(null)), "Production");
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(ResendEmail.ClientName);

        Assert.Equal(TimeSpan.FromSeconds(10), client.Timeout);
    }

    private static void Shortened(IServiceCollection services) =>
        services.Configure<HttpClientFactoryOptions>(ResendEmail.ClientName, options =>
            options.HttpClientActions.Add(client => client.Timeout = TimeSpan.FromMilliseconds(300)));

    [Fact]
    public async Task WithoutABaseAddressTheAdapterPostsToResend()
    {
        await using var bench = await DeliveryBench.StartAsync(edit: settings => settings["Delivery:Resend:BaseAddress"] = null);

        Assert.Equal(new Uri("https://api.resend.com"), bench.Services.GetRequiredService<ResendEmail>().Endpoint);
        Assert.Equal(new Uri("https://api.resend.com"), ResendEmail.ProviderAddress);
    }
}
