using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace SaasBtp.Testing;

/// <summary>
/// A local stub of the two providers of the identity service's delivery port (ADR-ARCH-045): an HTTP
/// server on the loopback that answers Twilio's and Resend's send endpoints and records every request
/// it receives, so that a test reads what was sent, and to whom (BP-002 contract.md section 9: the
/// "Integration" and "Host (identity)" levels deliver against it). The identity host is pointed at
/// it with <c>Delivery__Twilio__BaseAddress</c> and <c>Delivery__Resend__BaseAddress</c>, which it
/// honours in Development only.
/// </summary>
/// <remarks>
/// By default it answers as the providers' documentation shapes a success, read on 2026-11-29: a
/// <c>POST /2010-04-01/Accounts/{AccountSid}/Messages.json</c> with 201 and a <c>sid</c> of
/// <c>SM</c> then 32 hexadecimal digits
/// (https://www.twilio.com/docs/messaging/api/message-resource, https://www.twilio.com/docs/usage/twilios-response);
/// a <c>POST /emails</c> with 200 and an <c>id</c> (https://resend.com/docs/api-reference/emails/send-email).
/// Any other request is answered 404. <see cref="Answer"/> replaces the answer.
/// </remarks>
public sealed class ProviderStub : IAsyncDisposable
{
    private const string TwilioPathPrefix = "/2010-04-01/Accounts/";
    private const string TwilioPathSuffix = "/Messages.json";
    private const string ResendPath = "/emails";

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<StubRequest> _requests = new();
    private Func<StubRequest, StubAnswer> _answer = DefaultAnswer;

    private ProviderStub(WebApplication app) => _app = app;

    /// <summary>The address the stub listens on, <c>http://127.0.0.1:&lt;port&gt;</c>.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Every request received, in order.</summary>
    public IReadOnlyList<StubRequest> Requests => [.. _requests];

    /// <summary>Every request to Twilio's send endpoint, read as the SMS it sends.</summary>
    public IReadOnlyList<StubSms> Sms => [.. _requests.Where(IsTwilioSend).Select(StubSms.Of)];

    /// <summary>Every request to Resend's send endpoint, read as the e-mail it sends.</summary>
    public IReadOnlyList<StubEmail> Emails => [.. _requests.Where(IsResendSend).Select(StubEmail.Of)];

    /// <summary>Starts the stub on a free port of <c>127.0.0.1</c>.</summary>
    /// <param name="cancellationToken">Stops the start.</param>
    /// <returns>The started stub; dispose it to stop it.</returns>
    public static async Task<ProviderStub> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var stub = new ProviderStub(app);
        app.Run(stub.HandleAsync);

        await app.StartAsync(cancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        stub.Address = new Uri(address);
        return stub;
    }

    /// <summary>Answers every later request with what <paramref name="answer"/> returns for it.</summary>
    /// <param name="answer">The answer to each request.</param>
    public void Answer(Func<StubRequest, StubAnswer> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        _answer = answer;
    }

    /// <summary>The answer the stub gives by default, as described on the class.</summary>
    /// <param name="request">A request received.</param>
    /// <returns>201 with a <c>sid</c> to Twilio's send, 200 with an <c>id</c> to Resend's, 404 otherwise.</returns>
    public static StubAnswer DefaultAnswer(StubRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (IsTwilioSend(request))
            return new StubAnswer(201, JsonSerializer.Serialize(new Dictionary<string, object> { ["sid"] = "SM" + Hex(16), ["status"] = "queued" }));

        if (IsResendSend(request))
            return new StubAnswer(200, JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = Guid.NewGuid().ToString() }));

        return new StubAnswer(404);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static bool IsTwilioSend(StubRequest request) =>
        request.Method == HttpMethods.Post
        && request.Path.StartsWith(TwilioPathPrefix, StringComparison.Ordinal)
        && request.Path.EndsWith(TwilioPathSuffix, StringComparison.Ordinal);

    private static bool IsResendSend(StubRequest request) =>
        request.Method == HttpMethods.Post && request.Path == ResendPath;

    private static string Hex(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));

    private async Task HandleAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(context.RequestAborted);
        var request = new StubRequest(
            context.Request.Method,
            context.Request.Path.Value ?? "",
            context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            body);
        _requests.Enqueue(request);

        var answer = _answer(request);
        if (answer.Delay > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(answer.Delay, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (answer.Abort)
        {
            context.Abort();
            return;
        }

        context.Response.StatusCode = answer.Status;
        if (answer.Location is not null)
            context.Response.Headers.Location = answer.Location;

        if (answer.Json is not null)
        {
            context.Response.ContentType = answer.ContentType ?? "application/json";
            if (answer.BodyDelay > TimeSpan.Zero)
            {
                // The status and headers first, then the body after the delay: a provider that stalls mid-answer.
                await context.Response.StartAsync(context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                try
                {
                    await Task.Delay(answer.BodyDelay, context.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            await context.Response.WriteAsync(answer.Json, context.RequestAborted);
        }
    }
}

/// <summary>A request <see cref="ProviderStub"/> received.</summary>
/// <param name="Method">Its HTTP method.</param>
/// <param name="Path">Its path.</param>
/// <param name="Headers">Its headers, by name, any case.</param>
/// <param name="Body">Its body, read as UTF-8.</param>
public sealed record StubRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body)
{
    /// <summary>The value of the header <paramref name="name"/>, if it was sent.</summary>
    /// <param name="name">The header's name.</param>
    /// <returns>Its value, or null.</returns>
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    /// <summary>The body read as an HTML form (<c>application/x-www-form-urlencoded</c>).</summary>
    /// <returns>Each field, by name.</returns>
    public IReadOnlyDictionary<string, string> Form() =>
        QueryHelpers.ParseQuery(Body).ToDictionary(field => field.Key, field => field.Value.ToString(), StringComparer.Ordinal);
}

/// <summary>How <see cref="ProviderStub"/> answers a request.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Json">A JSON body, if any.</param>
/// <param name="Delay">A delay before answering, so that a client times out.</param>
/// <param name="Abort">Whether the connection is aborted instead of answered.</param>
/// <param name="Location">A <c>Location</c> header, for a redirect.</param>
/// <param name="BodyDelay">A delay between the headers, sent at once, and the JSON body.</param>
/// <param name="ContentType">The body's <c>Content-Type</c>, <c>application/json</c> unless given.</param>
public sealed record StubAnswer(
    int Status,
    string? Json = null,
    TimeSpan Delay = default,
    bool Abort = false,
    string? Location = null,
    TimeSpan BodyDelay = default,
    string? ContentType = null);

/// <summary>An SMS a request to Twilio's send endpoint sends.</summary>
/// <param name="AccountSid">The account in its path.</param>
/// <param name="To">Its <c>To</c> field.</param>
/// <param name="From">Its <c>From</c> field.</param>
/// <param name="Body">Its <c>Body</c> field.</param>
public sealed record StubSms(string AccountSid, string? To, string? From, string? Body)
{
    internal static StubSms Of(StubRequest request)
    {
        var form = request.Form();
        var account = request.Path["/2010-04-01/Accounts/".Length..^"/Messages.json".Length];
        return new StubSms(account, form.GetValueOrDefault("To"), form.GetValueOrDefault("From"), form.GetValueOrDefault("Body"));
    }
}

/// <summary>An e-mail a request to Resend's send endpoint sends.</summary>
/// <param name="From">Its <c>from</c> field.</param>
/// <param name="To">Each address of its <c>to</c> field.</param>
/// <param name="Subject">Its <c>subject</c> field.</param>
/// <param name="Text">Its <c>text</c> field.</param>
/// <param name="HasHtml">Whether it has an <c>html</c> field.</param>
public sealed record StubEmail(string? From, IReadOnlyList<string> To, string? Subject, string? Text, bool HasHtml)
{
    internal static StubEmail Of(StubRequest request)
    {
        using var document = JsonDocument.Parse(request.Body);
        var root = document.RootElement;
        string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        var to = root.TryGetProperty("to", out var recipients)
            ? recipients.ValueKind == JsonValueKind.Array
                ? [.. recipients.EnumerateArray().Select(r => r.GetString() ?? "")]
                : new[] { recipients.GetString() ?? "" }
            : [];

        return new StubEmail(Text("from"), to, Text("subject"), Text("text"), root.TryGetProperty("html", out _));
    }

    /// <inheritdoc cref="object.ToString"/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"E-mail to {To.Count} recipient(s)");
}
