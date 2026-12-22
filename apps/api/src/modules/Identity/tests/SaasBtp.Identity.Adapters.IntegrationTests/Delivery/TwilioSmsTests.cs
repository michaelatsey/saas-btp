using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using SaasBtp.Identity.Adapters.Delivery;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// The SMS adapter against a local stub of Twilio's endpoint: the request Twilio's documentation
/// specifies (https://www.twilio.com/docs/messaging/api/message-resource, "Create a Message
/// resource"; https://www.twilio.com/docs/usage/requests-to-twilio, read on 2026-11-29), and every
/// failure returned as a failed send (#264, Done when 1 to 3).
/// </summary>
public sealed class TwilioSmsTests
{
    [Fact]
    public async Task ACodeIsPostedAsTwilioDocumentsTheRequestAndItsSidIsReturned()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var message = DeliveryBench.MessageOf("code");

        var result = await bench.SendAsync(DeliveryBench.Phone, message);

        var request = Assert.Single(bench.Stub.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal($"/2010-04-01/Accounts/{DeliveryBench.AccountSid}/Messages.json", request.Path);
        Assert.StartsWith("application/x-www-form-urlencoded", request.Header("Content-Type"), StringComparison.Ordinal);
        var authorization = AuthenticationHeaderValue.Parse(request.Header("Authorization")!);
        Assert.Equal("Basic", authorization.Scheme);
        Assert.Equal($"{DeliveryBench.ApiKeySid}:{DeliveryBench.ApiKeySecret}", Encoding.UTF8.GetString(Convert.FromBase64String(authorization.Parameter!)));

        var sms = Assert.Single(bench.Stub.Sms);
        Assert.Equal("+2250747318432", sms.To);
        Assert.Equal(DeliveryBench.SenderId, sms.From);
        Assert.Equal(DeliveryBench.Renderer.Sms(message).Text, sms.Body);
        Assert.Equal(3, request.Form().Count);

        Assert.True(result.IsSuccess);
        Assert.Matches("^SM[0-9a-f]{32}$", result.Value.ProviderMessageId);
    }

    /// <summary>
    /// With the Auth Token that verifies its callbacks, each message asks Twilio for its delivery statuses at the
    /// identity host's own endpoint (#265): "provide your status callback URL in the StatusCallback parameter of
    /// each message" (https://www.twilio.com/docs/messaging/guides/track-outbound-message-status, dateModified
    /// 2026-03-09).
    /// </summary>
    [Fact]
    public async Task WithTheAuthTokenEachMessageNamesTheHostsStatusCallback()
    {
        await using var bench = await DeliveryBench.StartAsync(edit: settings => settings["Delivery:Twilio:AuthToken"] = DeliveryBench.AuthToken);

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsSuccess);
        var form = Assert.Single(bench.Stub.Requests).Form();
        Assert.Equal(4, form.Count);
        Assert.Equal($"{DeliveryBench.Origin}/delivery-statuses/sms", form["StatusCallback"]);
    }

    /// <summary>Without the Auth Token, no callback could be verified: the request asks for none, and is unchanged.</summary>
    [Fact]
    public async Task WithoutTheAuthTokenNoMessageNamesAStatusCallback()
    {
        await using var bench = await DeliveryBench.StartAsync();

        await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        var form = Assert.Single(bench.Stub.Requests).Form();
        Assert.Equal(["Body", "From", "To"], form.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The callback's URL needs both the Auth Token and a valid identity origin: without either, none is named. (A send
    /// without the Messages group fails before any request, so this is checked on the URL itself.)
    /// </summary>
    [Fact]
    public void TheStatusCallbackNeedsTheAuthTokenAndAValidMessagesGroup()
    {
        var messages = new MessagesOptions
        {
            PlatformName = DeliveryBench.Messages.PlatformName,
            OperatorPhone = DeliveryBench.Messages.OperatorPhone,
            OperatorEmail = DeliveryBench.Messages.OperatorEmail,
            IdentityOrigin = DeliveryBench.Origin,
        };

        Assert.Equal($"{DeliveryBench.Origin}/delivery-statuses/sms", TwilioSms.StatusCallback(new TwilioOptions { AuthToken = DeliveryBench.AuthToken }, messages));
        Assert.Null(TwilioSms.StatusCallback(new TwilioOptions(), messages));
        Assert.Null(TwilioSms.StatusCallback(new TwilioOptions { AuthToken = DeliveryBench.AuthToken }, new MessagesOptions()));
        Assert.Null(TwilioSms.StatusCallback(
            new TwilioOptions { AuthToken = DeliveryBench.AuthToken },
            new MessagesOptions { PlatformName = messages.PlatformName, OperatorPhone = messages.OperatorPhone, OperatorEmail = messages.OperatorEmail, IdentityOrigin = "http://id.saasbtp.ci" }));
    }

    [Fact]
    public async Task TheSidTwilioAnswersIsTheOneReturned()
    {
        const string sid = "SM00112233445566778899aabbccddeeff";
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(201, $$"""{"sid":"{{sid}}","status":"queued"}"""));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(sid, result.Value.ProviderMessageId);
    }

    public static readonly TheoryData<int, string?> RefusedAnswers = new()
    {
        { 400, """{"code":21211,"message":"The 'To' number +2250747318432 is not a valid phone number.","more_info":"https://www.twilio.com/docs/errors/21211","status":400}""" },
        { 401, """{"code":20003,"message":"Authenticate","more_info":"https://www.twilio.com/docs/errors/20003","status":401}""" },
        { 403, null },
        { 404, """{"status":404,"message":"The requested resource was not found"}""" },
        { 422, null },
        // Twilio does not process a request it answers 429 (#489); Resend's 429 stays unavailable (ResendEmailTests).
        { 429, """{"code":20429,"message":"Too Many Requests","more_info":"https://www.twilio.com/docs/errors/20429","status":429}""" },
        { 429, null },
    };

    [Theory]
    [MemberData(nameof(RefusedAnswers))]
    public async Task AnAnswerThatRefusesTheMessageIsARefusedSend(int status, string? body)
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(status, body));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsFailure);
        Assert.Equal(DeliveryErrors.Refused, result.Error);
    }

    public static readonly TheoryData<string, StubAnswer> UnavailableAnswers = new()
    {
        { "302, not followed", new StubAnswer(302, Location: "/elsewhere") },
        { "408", new StubAnswer(408) },
        { "500", new StubAnswer(500) },
        { "503", new StubAnswer(503) },
        { "aborted", new StubAnswer(0, Abort: true) },
        { "201 without a sid", new StubAnswer(201, """{"status":"queued"}""") },
        { "201 with a sid off its pattern", new StubAnswer(201, """{"sid":"MG00112233445566778899aabbccddeeff"}""") },
        { "201 not JSON", new StubAnswer(201, "<TwilioResponse/>") },
    };

    [Theory]
    [MemberData(nameof(UnavailableAnswers))]
    public async Task AnyOtherAnswerIsAnUnavailableSendAndNothingThrows(string answer, StubAnswer stubAnswer)
    {
        Assert.NotNull(answer);
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => stubAnswer);

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsFailure);
        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
        Assert.Single(bench.Stub.Requests);
    }

    /// <summary>
    /// An answer is read as bytes and parsed as UTF-8 JSON, whatever charset its <c>Content-Type</c>
    /// names: an unknown one fails no send, and throws nothing (diff review of #264, D1).
    /// </summary>
    [Theory]
    [InlineData(201, true)]
    [InlineData(400, false)]
    public async Task AnAnswerWithAnUnknownCharsetIsReadAsUtf8Json(int status, bool sent)
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(
            status,
            sent ? """{"sid":"SM00112233445566778899aabbccddeeff"}""" : """{"code":21211,"message":"Invalid","status":400}""",
            ContentType: "application/json; charset=no-such-charset"));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(sent, result.IsSuccess);
        if (sent)
            Assert.Equal("SM00112233445566778899aabbccddeeff", result.Value.ProviderMessageId);
        else
            Assert.Equal(DeliveryErrors.Refused, result.Error);
    }

    /// <summary>A body that does not parse, or is not of the expected shape, is the failed send of its status, on any status (D1).</summary>
    [Theory]
    [InlineData(201, "", false)]
    [InlineData(201, "{", false)]
    [InlineData(201, "[]", false)]
    [InlineData(201, """{"sid":42}""", false)]
    [InlineData(400, "", true)]
    [InlineData(400, "{", true)]
    [InlineData(400, """{"code":"21211"}""", true)]
    [InlineData(500, "{", false)]
    [InlineData(500, "[]", false)]
    public async Task ABodyThatDoesNotParseIsTheFailedSendOfItsStatus(int status, string body, bool refused)
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(status, body));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(refused ? DeliveryErrors.Refused : DeliveryErrors.Unavailable, result.Error);
    }

    /// <summary>
    /// A <c>sid</c> holding an unpaired surrogate escape parses as JSON but cannot be decoded
    /// (Microsoft Learn, <c>Utf8JsonReader.GetString</c>, Exceptions): the send is unavailable, and
    /// nothing throws (diff review of #264, D1).
    /// </summary>
    [Fact]
    public async Task ASidThatCannotBeDecodedIsAnUnavailableSend()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(201, """{"sid":"SM0011223344556677\uD800"}"""));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
    }

    [Fact]
    public async Task ATimeoutIsAnUnavailableSend()
    {
        await using var bench = await DeliveryBench.StartAsync(configure: services =>
            services.Configure<HttpClientFactoryOptions>(TwilioSms.ClientName, options =>
                options.HttpClientActions.Add(client => client.Timeout = TimeSpan.FromMilliseconds(200))));
        bench.Stub.Answer(_ => new StubAnswer(201, Delay: TimeSpan.FromSeconds(30)));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
    }

    /// <summary>
    /// The timeout covers the whole answer, its body included: a provider that sends its headers and
    /// stalls does not hold the caller's unit of work past it (code review of #264).
    /// </summary>
    [Fact]
    public async Task ABodyThatStallsAfterTheHeadersTimesOut()
    {
        await using var bench = await DeliveryBench.StartAsync(configure: services =>
            services.Configure<HttpClientFactoryOptions>(TwilioSms.ClientName, options =>
                options.HttpClientActions.Add(client => client.Timeout = TimeSpan.FromMilliseconds(300))));
        bench.Stub.Answer(_ => new StubAnswer(201, """{"sid":"SM00112233445566778899aabbccddeeff"}""", BodyDelay: TimeSpan.FromSeconds(30)));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"The send took {clock.Elapsed}.");
    }

    /// <summary>A body larger than any answer of the send is not read whole: the send fails instead.</summary>
    [Fact]
    public async Task AnOversizedAnswerIsAnUnavailableSend()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var padding = new string('x', 2 * 1024 * 1024);
        bench.Stub.Answer(_ => new StubAnswer(201, $$"""{"sid":"SM00112233445566778899aabbccddeeff","padding":"{{padding}}"}"""));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
    }

    [Fact]
    public async Task TheCallersCancellationIsNotAFailedSend()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(201, Delay: TimeSpan.FromSeconds(30)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"), cancellation.Token));
    }

    [Fact]
    public async Task WithoutABaseAddressTheAdapterPostsToTwilio()
    {
        await using var bench = await DeliveryBench.StartAsync(edit: settings => settings["Delivery:Twilio:BaseAddress"] = null);

        Assert.Equal(new Uri("https://api.twilio.com"), bench.Services.GetRequiredService<TwilioSms>().Endpoint);
        Assert.Equal(new Uri("https://api.twilio.com"), TwilioSms.ProviderAddress);
    }

    [Fact]
    public void TheClientTimesOutAfterTenSeconds()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration(DeliveryBench.Settings(null)), "Production");
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(TwilioSms.ClientName);

        Assert.Equal(TimeSpan.FromSeconds(10), client.Timeout);
    }
}
