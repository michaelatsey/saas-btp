using System.Net.Http.Headers;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The delivery statuses Twilio and Resend report, received on the identity host's real pipeline and recorded in
/// PostgreSQL (#265; contract.md §2 "Delivery statuses", §3.5; ADR-ARCH-045 decision 2; ADR-ARCH-057 decision 3;
/// ADR-ARCH-075). A callback signed as its provider documents is recorded against the message it names, and is
/// read back through the provider's identifier that <c>identity.notice_sends</c> keeps, on the account of its
/// notice; one unsigned, forged or otherwise refused is answered 403 and records nothing.
/// </summary>
/// <remarks>
/// <para>
/// Each signature is computed here from the providers' documented steps, not by the host's code. Twilio
/// (https://www.twilio.com/docs/usage/security, "Validating requests", dateModified 2026-10-14): the full URL, then
/// each POST parameter's name and value sorted "using Unix-style case-sensitive sorting order", HMAC-SHA1 keyed with
/// the Auth Token, Base64. Resend through Svix (https://docs.svix.com/receiving/verifying-payloads/how-manual): HMAC-SHA256
/// of <c>{svix-id}.{svix-timestamp}.{body}</c>, keyed with the base64 part of the secret after <c>whsec_</c>,
/// sent as <c>v1,{base64}</c>.
/// </para>
/// <para>
/// The secrets are fakes. The webhook secret is built at run time, so that no <c>whsec_</c> value is written in a
/// source file.
/// </para>
/// </remarks>
public sealed class DeliveryStatusCallbackTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string SmsPath = "/delivery-statuses/sms";

    private const string EmailPath = "/delivery-statuses/email";

    /// <summary>The URL Twilio signs: the identity origin of <see cref="HostSettings.Delivery"/> and the path.</summary>
    private const string SmsUrl = "https://id.saasbtp.ci" + SmsPath;

    private const string AuthToken = "fake-twilio-auth-token-4Kp9";

    private const string OtherAuthToken = "fake-twilio-auth-token-8Wd3";

    private static readonly byte[] WebhookKey = Encoding.UTF8.GetBytes("fake-resend-webhook-key-2Vn6!!");

    private static readonly byte[] OtherWebhookKey = Encoding.UTF8.GetBytes("fake-resend-webhook-key-7Jc1!!");

    private static string WebhookSecret => "whsec_" + Convert.ToBase64String(WebhookKey);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASignedTwilioCallbackIsRecordedAndReadOnTheAccountOfItsNotice()
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "delivered", errorCode: null);

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal([$"sms|{sid}|delivered||"], await StatusesOfAsync(person, account));
    }

    /// <summary>
    /// A status may arrive before its send is recorded (ADR-ARCH-075 decision 6, no foreign key): it is recorded, and
    /// read on the notice's account once the send's row is there.
    /// </summary>
    [Fact]
    public async Task AStatusArrivingBeforeItsSendIsRecordedAndReadOnceTheSendIs()
    {
        await using var person = await StartAsync();
        var sid = "SM" + Guid.NewGuid().ToString("N");
        var form = TwilioForm(sid, "sent", errorCode: null);

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(["1"], await person.ReadAsync("select count(*)::text from identity.delivery_statuses where provider_message_id = @id", ("id", sid)));

        var (account, _) = await SeedSendOfAsync("sms", sid);

        Assert.Equal([$"sms|{sid}|sent||"], await StatusesOfAsync(person, account));
    }

    [Fact]
    public async Task ATwilioErrorCodeIsRecordedWithItsStatus()
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "undelivered", errorCode: "30008");

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal([$"sms|{sid}|undelivered|30008|"], await StatusesOfAsync(person, account));
    }

    /// <summary>Twilio's form may name its charset: the media type is compared, not the whole header.</summary>
    [Fact]
    public async Task ATwilioCallbackWhoseContentTypeNamesItsCharsetIsRecorded()
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "sent", errorCode: null);

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form), "application/x-www-form-urlencoded; charset=utf-8");

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal([$"sms|{sid}|sent||"], await StatusesOfAsync(person, account));
    }

    [Fact]
    public async Task ATwilioCallbackReplayedIsRecordedOnce()
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "sent", errorCode: null);
        var signature = TwilioSignature(AuthToken, SmsUrl, form);

        Assert.Equal(HttpStatusCode.OK, (await PostTwilioAsync(person, form, signature)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostTwilioAsync(person, form, signature)).StatusCode);

        Assert.Equal([$"sms|{sid}|sent||"], await StatusesOfAsync(person, account));
    }

    public static readonly TheoryData<string> RefusedTwilioCallbacks =
    [
        "unsigned", "another token", "body changed after signing", "another media type", "shared key", "signed twice",
    ];

    /// <summary>A callback with a missing or wrong signature, or that this host does not verify, is refused and records nothing.</summary>
    [Theory]
    [MemberData(nameof(RefusedTwilioCallbacks))]
    public async Task ATwilioCallbackNotSignedWithTheAuthTokenIsRefusedAndRecordsNothing(string callback)
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "delivered", errorCode: null);
        var signature = TwilioSignature(AuthToken, SmsUrl, form);

        using var request = TwilioRequest(form, signature);
        switch (callback)
        {
            case "unsigned":
                request.Headers.Remove("X-Twilio-Signature");
                break;
            case "another token":
                request.Headers.Remove("X-Twilio-Signature");
                request.Headers.TryAddWithoutValidation("X-Twilio-Signature", TwilioSignature(OtherAuthToken, SmsUrl, form));
                break;
            case "body changed after signing":
                request.Content = new FormUrlEncodedContent(TwilioForm(sid, "read", errorCode: null));
                break;
            case "another media type":
                request.Content = new StringContent(FormText(form), Encoding.UTF8, "text/plain");
                break;
            case "shared key":
                request.Headers.TryAddWithoutValidation("X-Twilio-Webhooks-Signature-Settings", "key=KS00000000000000000000000000000000,algorithm=HMAC_SHA1");
                break;
            case "signed twice":
                request.Headers.TryAddWithoutValidation("X-Twilio-Signature", signature);
                break;
        }

        var answer = await person.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsByteArrayAsync(Token));
        Assert.Empty(await StatusesOfAsync(person, account));
    }

    [Fact]
    public async Task AFieldTwilioGivesTwiceIsRefused()
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        List<KeyValuePair<string, string>> form = [.. TwilioForm(sid, "delivered", errorCode: null), new("MessageStatus", "failed")];

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await StatusesOfAsync(person, account));
    }

    /// <summary>A signed form of more fields than any status callback holds is refused, not answered as a failure.</summary>
    [Fact]
    public async Task ASignedTwilioFormOfMoreFieldsThanTheReaderTakesIsRefused()
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        List<KeyValuePair<string, string>> form =
            [.. TwilioForm(sid, "delivered", errorCode: null), .. Enumerable.Range(0, 1100).Select(i => new KeyValuePair<string, string>($"F{i}", "x"))];

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await StatusesOfAsync(person, account));
    }

    /// <summary>A body above 64 KB is answered 413, whether or not its length is declared, and records nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACallbackAbove64KilobytesIsTooLargeAndRecordsNothing(bool lengthDeclared)
    {
        await using var person = await StartAsync();
        var (account, sid) = await SeedSendAsync("sms", "SM");
        List<KeyValuePair<string, string>> form = [.. TwilioForm(sid, "delivered", errorCode: null), new("Padding", new string('x', 64 * 1024))];

        using var request = TwilioRequest(form, TwilioSignature(AuthToken, SmsUrl, form));
        if (!lengthDeclared)
        {
            var bytes = Encoding.UTF8.GetBytes(FormText(form));
            request.Content = new StreamContent(new UndeclaredLengthStream(bytes));
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/x-www-form-urlencoded");
        }

        var answer = await person.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsByteArrayAsync(Token));
        Assert.Empty(await StatusesOfAsync(person, account));
    }

    [Fact]
    public async Task ASignedTwilioCallbackWithoutAMessageSidIsMalformedAndRecordsNothing()
    {
        await using var person = await StartAsync();
        var (account, _) = await SeedSendAsync("sms", "SM");
        List<KeyValuePair<string, string>> form = [new("MessageStatus", "delivered"), new("AccountSid", "AC00000000000000000000000000000000")];

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Empty(await StatusesOfAsync(person, account));
    }

    /// <summary>
    /// With no Auth Token the endpoint refuses every callback and the host still starts (#265, the maintainer's
    /// constraint): a callback signed with any token is refused, and a Warning names the setting, never a value.
    /// </summary>
    [Fact]
    public async Task WithNoAuthTokenEveryTwilioCallbackIsRefused()
    {
        await using var person = await StartAsync(authToken: null);
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "delivered", errorCode: null);

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await StatusesOfAsync(person, account));
        Assert.Contains(person.Host.Logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Delivery:Twilio:AuthToken", StringComparison.Ordinal));
    }

    /// <summary>The URL Twilio signed is built from <c>Messages:IdentityOrigin</c>: without it, nothing can be verified.</summary>
    [Fact]
    public async Task WithTheAuthTokenButNoMessagesEveryTwilioCallbackIsRefused()
    {
        await using var person = await StartAsync(configure: builder =>
        {
            foreach (var name in HostSettings.MessagesGroup)
                builder.UseSetting(name.Replace("__", ":", StringComparison.Ordinal), "");
        });
        var (account, sid) = await SeedSendAsync("sms", "SM");
        var form = TwilioForm(sid, "delivered", errorCode: null);

        var answer = await PostTwilioAsync(person, form, TwilioSignature(AuthToken, SmsUrl, form));

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await StatusesOfAsync(person, account));
        Assert.Contains(person.Host.Logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Messages", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASignedResendCallbackIsRecordedAndReadOnTheAccountOfItsNotice()
    {
        await using var person = await StartAsync();
        var (account, emailId) = await SeedSendAsync("email", null);
        var eventId = EventId();
        var body = ResendBody("email.delivered", emailId);

        var answer = await PostResendAsync(person, body, eventId, Now(person), WebhookKey);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal([$"email|{emailId}|email.delivered||{eventId}"], await StatusesOfAsync(person, account));
        Assert.Equal(["2050-06-01 07:59:58+00"], await person.ReadAsync("select reported_at::text from identity.delivery_statuses where event_id = @id", ("id", eventId)));
    }

    /// <summary>An event's instant written with an offset other than UTC is recorded as the same instant, in UTC.</summary>
    [Fact]
    public async Task AResendInstantWithAnOffsetIsRecordedAsTheSameInstant()
    {
        await using var person = await StartAsync();
        var (account, emailId) = await SeedSendAsync("email", null);
        var eventId = EventId();
        var body = ResendBody("email.delivered", emailId).Replace("\"2050-06-01T07:59:58.000Z\"", "\"2050-06-01T08:59:58.000+01:00\"", StringComparison.Ordinal);

        var answer = await PostResendAsync(person, body, eventId, Now(person), WebhookKey);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal([$"email|{emailId}|email.delivered||{eventId}"], await StatusesOfAsync(person, account));
        Assert.Equal(["2050-06-01 07:59:58+00"], await person.ReadAsync("select reported_at::text from identity.delivery_statuses where event_id = @id", ("id", eventId)));
    }

    /// <summary>
    /// Two events of one type for one message are two reports (two clicks, two delays), told apart by their
    /// <c>svix-id</c>; a retry keeps its <c>svix-id</c> and adds nothing.
    /// </summary>
    [Fact]
    public async Task TwoResendEventsOfOneTypeAreTwoRowsAndTheRetryOfEitherAddsNone()
    {
        await using var person = await StartAsync();
        var (account, emailId) = await SeedSendAsync("email", null);
        var first = EventId();
        var second = EventId();
        var body = ResendBody("email.delivery_delayed", emailId);

        foreach (var eventId in new[] { first, second, first, second })
            Assert.Equal(HttpStatusCode.OK, (await PostResendAsync(person, body, eventId, Now(person), WebhookKey)).StatusCode);

        Assert.Equal(
            new[] { $"email|{emailId}|email.delivery_delayed||{first}", $"email|{emailId}|email.delivery_delayed||{second}" }.Order(StringComparer.Ordinal),
            (await StatusesOfAsync(person, account)).Order(StringComparer.Ordinal));
    }

    public static readonly TheoryData<string> RefusedResendCallbacks =
    [
        "unsigned", "another secret", "body changed after signing", "stale", "ahead", "no id", "no timestamp",
    ];

    [Theory]
    [MemberData(nameof(RefusedResendCallbacks))]
    public async Task AResendCallbackNotSignedWithTheWebhookSecretIsRefusedAndRecordsNothing(string callback)
    {
        await using var person = await StartAsync();
        var (account, emailId) = await SeedSendAsync("email", null);
        var body = ResendBody("email.delivered", emailId);
        var now = Now(person);
        var timestamp = callback switch
        {
            "stale" => now - 301,
            "ahead" => now + 301,
            _ => now,
        };
        using var request = ResendRequest(body, EventId(), timestamp, callback == "another secret" ? OtherWebhookKey : WebhookKey);
        switch (callback)
        {
            case "unsigned":
                request.Headers.Remove("svix-signature");
                break;
            case "body changed after signing":
                request.Content = Json(ResendBody("email.bounced", emailId));
                break;
            case "no id":
                request.Headers.Remove("svix-id");
                break;
            case "no timestamp":
                request.Headers.Remove("svix-timestamp");
                break;
        }

        var answer = await person.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsByteArrayAsync(Token));
        Assert.Empty(await StatusesOfAsync(person, account));
    }

    /// <summary>A signed event that is no message's status (a contact or a domain event) is answered and recorded nowhere.</summary>
    [Fact]
    public async Task ASignedResendEventThatIsNoMessagesStatusIsAnsweredAndRecordsNothing()
    {
        await using var person = await StartAsync();
        var before = await CountAsync(person);
        var body = """{"type":"contact.created","created_at":"2050-06-01T07:59:58.000Z","data":{"id":"e169aa45-1ecf-4183-9955-b1499d5701d3"}}""";

        var answer = await PostResendAsync(person, body, EventId(), Now(person), WebhookKey);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(before, await CountAsync(person));
    }

    [Fact]
    public async Task WithNoWebhookSecretEveryResendCallbackIsRefused()
    {
        await using var person = await StartAsync(webhookSecret: null);
        var (account, emailId) = await SeedSendAsync("email", null);

        var answer = await PostResendAsync(person, ResendBody("email.delivered", emailId), EventId(), Now(person), WebhookKey);

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Empty(await StatusesOfAsync(person, account));
        Assert.Contains(person.Host.Logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Delivery:Resend:WebhookSecret", StringComparison.Ordinal));
    }

    /// <summary>
    /// No log entry of a callback holds the message's identifier, the signature or a secret (contract.md §6), whatever
    /// its outcome.
    /// </summary>
    [Fact]
    public async Task NoLogEntryOfACallbackHoldsAnIdentifierASignatureOrASecret()
    {
        await using var person = await StartAsync();
        var (_, sid) = await SeedSendAsync("sms", "SM");
        var (_, emailId) = await SeedSendAsync("email", null);
        var form = TwilioForm(sid, "delivered", errorCode: null);
        var twilioSignature = TwilioSignature(AuthToken, SmsUrl, form);
        var eventId = EventId();
        var body = ResendBody("email.delivered", emailId);
        var now = Now(person);
        var resendSignature = SvixSignature(WebhookKey, eventId, now, body);

        await PostTwilioAsync(person, form, twilioSignature);
        await PostTwilioAsync(person, form, TwilioSignature(OtherAuthToken, SmsUrl, form));
        await PostResendAsync(person, body, eventId, now, WebhookKey);
        await PostResendAsync(person, body, eventId, now, OtherWebhookKey);

        string[] forbidden = [sid, emailId, eventId, twilioSignature, resendSignature, AuthToken, WebhookSecret, Convert.ToBase64String(WebhookKey)];
        foreach (var entry in person.Host.Logs.Entries)
        {
            foreach (var value in forbidden)
            {
                Assert.DoesNotContain(value, entry.Message, StringComparison.Ordinal);
                Assert.All(entry.Properties, property => Assert.DoesNotContain(value, property, StringComparison.Ordinal));
                Assert.DoesNotContain(value, entry.Exception ?? "", StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Starts the host with both callback secrets unless a test leaves one unset.</summary>
    private Task<PersonRequests> StartAsync(string? authToken = AuthToken, string? webhookSecret = "", Action<IWebHostBuilder>? configure = null) =>
        PersonRequests.StartAsync(database, builder =>
        {
            if (authToken is not null)
                builder.UseSetting("Delivery:Twilio:AuthToken", authToken);
            if (webhookSecret is not null)
                builder.UseSetting("Delivery:Resend:WebhookSecret", webhookSecret.Length == 0 ? WebhookSecret : webhookSecret);
            configure?.Invoke(builder);
        });

    /// <summary>
    /// Seeds, as the container's superuser, a notice of a new account and the provider's acceptance of it, under a
    /// fresh identifier of the provider's form: Twilio's <c>SM</c> and 32 hexadecimal digits, Resend's a UUID.
    /// </summary>
    private Task<(Guid Account, string ProviderMessageId)> SeedSendAsync(string channel, string? prefix) =>
        SeedSendOfAsync(channel, prefix is null ? Guid.NewGuid().ToString("D") : prefix + Guid.NewGuid().ToString("N"));

    private async Task<(Guid Account, string ProviderMessageId)> SeedSendOfAsync(string channel, string providerMessageId)
    {
        var account = Guid.CreateVersion7();
        var notice = Guid.CreateVersion7();
        var recipient = channel == "sms" ? ("phone", "+2250747318432") : ("email", "awa.kone@example.ci");
        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            """
            insert into identity.notices (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content,
              event_at, retry_rule, recorded_at, attempts, next_attempt_at, sent_at)
            values (@notice, @account, @kind, @value, @value, 'contact_added', '{}'::jsonb, now(), 'day', now(), 0, now(), now());
            insert into identity.notice_sends (id, notice_id, channel, provider_message_id, accepted_at)
            values (@send, @notice, @channel, @provider, now());
            """,
            connection);
        command.Parameters.AddWithValue("notice", notice);
        command.Parameters.AddWithValue("account", account);
        command.Parameters.AddWithValue("kind", recipient.Item1);
        command.Parameters.AddWithValue("value", recipient.Item2);
        command.Parameters.AddWithValue("send", Guid.CreateVersion7());
        command.Parameters.AddWithValue("channel", channel);
        command.Parameters.AddWithValue("provider", providerMessageId);
        await command.ExecuteNonQueryAsync(Token);
        return (account, providerMessageId);
    }

    /// <summary>
    /// The statuses of <paramref name="account"/>'s notices, read as the console will read them: through the provider's
    /// identifier each notice's send keeps. Each row is <c>channel|identifier|status|error code|event identifier</c>.
    /// </summary>
    private static Task<List<string>> StatusesOfAsync(PersonRequests person, Guid account) => person.ReadAsync(
        """
        select s.channel || '|' || s.provider_message_id || '|' || s.status || '|' || coalesce(s.error_code, '') || '|' || coalesce(s.event_id, '')
        from identity.delivery_statuses s
        join identity.notice_sends n on n.provider_message_id = s.provider_message_id and n.channel = s.channel
        join identity.notices o on o.id = n.notice_id
        where o.account_id = @account
        order by s.id
        """,
        ("account", account));

    private static async Task<string> CountAsync(PersonRequests person) =>
        Assert.Single(await person.ReadAsync("select count(*)::text from identity.delivery_statuses"));

    private static List<KeyValuePair<string, string>> TwilioForm(string sid, string status, string? errorCode)
    {
        // The parameters of Twilio's status callback request
        // (https://www.twilio.com/docs/messaging/guides/track-outbound-message-status, dateModified 2026-03-09).
        List<KeyValuePair<string, string>> form =
        [
            new("AccountSid", "AC00000000000000000000000000000000"),
            new("ApiVersion", "2010-04-01"),
            new("From", "SaaS BTP"),
            new("MessageSid", sid),
            new("MessageStatus", status),
            new("SmsSid", sid),
            new("SmsStatus", status),
            new("To", "+2250747318432"),
        ];
        if (errorCode is not null)
            form.Add(new("ErrorCode", errorCode));
        return form;
    }

    /// <summary>Twilio's signature of a POST, from its documented steps.</summary>
    private static string TwilioSignature(string authToken, string url, IEnumerable<KeyValuePair<string, string>> form)
    {
        var data = new StringBuilder(url);
        foreach (var (name, value) in form.OrderBy(pair => pair.Key, StringComparer.Ordinal).ThenBy(pair => pair.Value, StringComparer.Ordinal))
            data.Append(name).Append(value);
#pragma warning disable CA5350 // HMAC-SHA1 is the algorithm Twilio documents for its signature, and the only one it uses with the Auth Token.
        return Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(authToken), Encoding.UTF8.GetBytes(data.ToString())));
#pragma warning restore CA5350
    }

    private static string FormText(IEnumerable<KeyValuePair<string, string>> form) =>
        string.Join("&", form.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    private static HttpRequestMessage TwilioRequest(IEnumerable<KeyValuePair<string, string>> form, string signature, string? contentType = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, SmsPath)
        {
            Content = new StringContent(FormText(form), Encoding.UTF8),
        };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType ?? "application/x-www-form-urlencoded");
        request.Headers.TryAddWithoutValidation("X-Twilio-Signature", signature);
        return request;
    }

    private static async Task<HttpResponseMessage> PostTwilioAsync(
        PersonRequests person, IEnumerable<KeyValuePair<string, string>> form, string signature, string? contentType = null)
    {
        using var request = TwilioRequest(form, signature, contentType);
        return await person.Client.SendAsync(request, Token);
    }

    private static string EventId() => "msg_" + Guid.NewGuid().ToString("N");

    private static long Now(PersonRequests person) => person.Clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>A Resend event (https://resend.com/docs/webhooks/emails/sent), two seconds before the test's clock.</summary>
    private static string ResendBody(string type, string emailId) =>
        $$$"""{"type":"{{{type}}}","created_at":"2050-06-01T07:59:58.000Z","data":{"created_at":"2050-06-01T07:59:57.000Z","email_id":"{{{emailId}}}","from":"SaaS BTP <codes@notify.saasbtp.ci>","to":["awa.kone@example.ci"],"subject":"Contact ajouté"}}""";

    /// <summary>Svix's signature, from its documented steps.</summary>
    private static string SvixSignature(byte[] key, string eventId, long timestamp, string body) =>
        Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{eventId}.{timestamp}.{body}")));

    private static StringContent Json(string body)
    {
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        return content;
    }

    private static HttpRequestMessage ResendRequest(string body, string eventId, long timestamp, byte[] key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, EmailPath) { Content = Json(body) };
        request.Headers.TryAddWithoutValidation("svix-id", eventId);
        request.Headers.TryAddWithoutValidation("svix-timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("svix-signature", "v1," + SvixSignature(key, eventId, timestamp, body));
        return request;
    }

    private static async Task<HttpResponseMessage> PostResendAsync(PersonRequests person, string body, string eventId, long timestamp, byte[] key)
    {
        using var request = ResendRequest(body, eventId, timestamp, key);
        return await person.Client.SendAsync(request, Token);
    }

    /// <summary>A body whose length the client does not declare, so the host counts it as it reads.</summary>
    private sealed class UndeclaredLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
