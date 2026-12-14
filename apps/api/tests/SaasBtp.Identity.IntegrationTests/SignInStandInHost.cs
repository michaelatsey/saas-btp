using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The identity host's real pipeline in process, with a stand-in for the sign-in pages (#318), which a code
/// would have to reach through a provider: an authorization request the host validated, carrying a test
/// header, is completed for the account the header names (#272). A request without that header reaches the
/// pages themselves.
/// </summary>
/// <remarks>
/// <para>
/// The stand-in replaces the host's authorization endpoint, for its own requests only, as routing selects it
/// (a <see cref="MatcherPolicy"/>): it keeps that endpoint's metadata, so the host's own declaration is what
/// lets it run without a token, and it runs after the host's whole pipeline, hence inside its
/// <c>OpenIddictUnitOfWorkMiddleware</c>. The module's own completion is internal to it (ADR-ARCH-058
/// decision 1), so the stand-in creates the authorization and its principal through OpenIddict's public
/// managers, with the claims, the destinations and the property of the module's <c>AuthorizationSignIn</c>,
/// which the module's own tests prove: these tests prove what the host adds to it, and nothing of it.
/// </para>
/// <para>
/// The scheduler's hosted service is removed: advancing the clock runs no job.
/// </para>
/// </remarks>
internal sealed class SignInStandInHost(
    string connectionString, TimeProvider? clock = null, Action<IWebHostBuilder>? configure = null) : WebApplicationFactory<Program>
{
    public const string ClientId = "saasbtp-field";

    private const string AccountHeader = "X-Test-Account";

    private const string ContactHeader = "X-Test-Contact";

    /// <summary>Every log event the host writes to this provider.</summary>
    public CapturedEvents Logs { get; } = new();

    /// <summary>Runs once the stand-in has created the session's authorization, before OpenIddict writes its code.</summary>
    public Func<Task>? SessionCreated { get; set; }

    /// <summary>Runs once OpenIddict has written its code and its answer, in the request's unit of work.</summary>
    public Func<Task>? CodeWritten { get; set; }

    /// <summary>The host, once its two clients, the field client and the web client, are in the store.</summary>
    public async Task<HttpClient> StartAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (!Logs.Entries.Any(entry => entry.Message == HostSettings.FieldClientRegistered)
               || !Logs.Entries.Any(entry => entry.Message == HostSettings.WebClientRegistered))
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        return client;
    }

    /// <summary>
    /// Sends the authorization request of <paramref name="clientId"/> (the field client's by default) for
    /// <paramref name="scope"/>, with an S256 challenge, signed in to <paramref name="account"/>.
    /// </summary>
    public static async Task<StandInAuthorization> AuthorizeAsync(
        HttpClient client,
        Guid account,
        string contact,
        string scope = "offline_access api identity sync",
        string clientId = ClientId,
        string redirectUri = HostSettings.FieldRedirectUri)
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var query = QueryString.Create(new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = scope,
            ["state"] = "state",
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, OpenIddictServer.AuthorizationPath + query);
        request.Headers.Add(AccountHeader, account.ToString());
        request.Headers.Add(ContactHeader, contact);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var code = response.Headers.Location is { } location
            ? Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query)["code"].ToString()
            : null;

        return new StandInAuthorization(response.StatusCode, code, verifier, clientId, redirectUri);
    }

    /// <summary>Sends <paramref name="form"/> to the host's token endpoint.</summary>
    public static async Task<(HttpStatusCode Status, JsonElement? Body)> TokenAsync(HttpClient client, Dictionary<string, string> form)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await client.PostAsync(new Uri(OpenIddictServer.TokenPath, UriKind.Relative), content, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        // No body, or the text of the exception page Development adds to a 500.
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
            return (response.StatusCode, null);
        using var document = JsonDocument.Parse(body);
        return (response.StatusCode, document.RootElement.Clone());
    }

    /// <summary>
    /// Exchanges the code of <paramref name="authorization"/> as the client that asked for it, with
    /// <paramref name="extra"/> added to the form (a client assertion, for the web client).
    /// </summary>
    public static Task<(HttpStatusCode Status, JsonElement? Body)> ExchangeAsync(
        HttpClient client, StandInAuthorization authorization, IReadOnlyDictionary<string, string>? extra = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = authorization.ClientId,
            ["redirect_uri"] = authorization.RedirectUri,
            ["code"] = authorization.Code!,
            ["code_verifier"] = authorization.Verifier,
        };
        foreach (var (name, value) in extra ?? new Dictionary<string, string>())
            form[name] = value;

        return TokenAsync(client, form);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        foreach (var (name, value) in HostSettings.Delivery())
            builder.UseSetting(name.Replace("__", ":", StringComparison.Ordinal), value);
        builder.UseSetting("ConnectionStrings:SaasBtp", connectionString);
        builder.UseSetting("Identity:FieldClient:RedirectUri", HostSettings.FieldRedirectUri);
        foreach (var (name, value) in HostSettings.WebClient())
            builder.UseSetting(name.Replace("__", ":", StringComparison.Ordinal), value);
        // The pages' settings (#318): the widget's site key, and the verifier the code request uses.
        builder.UseSetting("Turnstile:SiteKey", "0x4AAAAAAAstandinsitekey");
        builder.UseSetting("Turnstile:SecretKey", "fake-turnstile-secret");
        builder.UseSetting("Turnstile:Hostname", "id.example.test");
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            if (clock is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            }

            services.Remove(services.Single(service => service.ImplementationType?.FullName == "SaasBtp.Identity.Adapters.Scheduling.Scheduler"));
            services.AddSingleton<MatcherPolicy>(new StandIn(this));
        });
        configure?.Invoke(builder);
    }

    private async Task SignInAsync(HttpContext context)
    {
        var cancellationToken = context.RequestAborted;
        var request = context.GetOpenIddictServerRequest()!;
        var applications = context.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = context.RequestServices.GetRequiredService<IOpenIddictAuthorizationManager>();
        var account = context.Request.Headers[AccountHeader].ToString();
        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken);
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application!, cancellationToken),
            CreationDate = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
            Status = Statuses.Valid,
            Subject = account,
            Type = AuthorizationTypes.AdHoc,
        };
        descriptor.Scopes.UnionWith(request.GetScopes());
        descriptor.Properties["contact"] = JsonSerializer.SerializeToElement(context.Request.Headers[ContactHeader].ToString());
        var session = await authorizations.GetIdAsync(await authorizations.CreateAsync(descriptor, cancellationToken), cancellationToken);
        if (SessionCreated is { } created)
            await created();

        var identity = new ClaimsIdentity("stand-in")
            .SetClaim(Claims.Subject, account)
            .SetClaim("sid", session)
            .SetClaim("contact_confirmed", true);
        identity.SetDestinations(static _ => [Destinations.AccessToken]);
        await context.SignInAsync(
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity).SetScopes(request.GetScopes()).SetAuthorizationId(session));
        if (CodeWritten is { } written)
            await written();
    }

    private sealed class StandIn(SignInStandInHost host) : MatcherPolicy, IEndpointSelectorPolicy
    {
        /// <summary>After routing's own policies, the method's among them.</summary>
        public override int Order => int.MaxValue;

        public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) =>
            endpoints.OfType<RouteEndpoint>().Any(endpoint => endpoint.RoutePattern.RawText == OpenIddictServer.AuthorizationPath);

        public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
        {
            for (var index = 0; index < candidates.Count; index++)
            {
                if (candidates.IsValidCandidate(index) && httpContext.Request.Headers.ContainsKey(AccountHeader))
                {
                    var endpoint = candidates[index].Endpoint;
                    candidates.ReplaceEndpoint(
                        index, new Endpoint(host.SignInAsync, endpoint.Metadata, "stand-in"), candidates[index].Values);
                }
            }

            return Task.CompletedTask;
        }
    }
}

/// <summary>
/// The answer to a stand-in's authorization request: a code when it redirected with one, the verifier of its
/// challenge, and the client and redirect URI the request named.
/// </summary>
internal sealed record StandInAuthorization(
    HttpStatusCode Status,
    string? Code,
    string Verifier,
    string ClientId = SignInStandInHost.ClientId,
    string RedirectUri = HostSettings.FieldRedirectUri);

/// <summary>Every log event with its message, its properties and its exception.</summary>
internal sealed class CapturedEvents : ILoggerProvider
{
    private readonly ConcurrentQueue<CapturedEvent> _entries = new();

    public IReadOnlyList<CapturedEvent> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<CapturedEvent> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.Select(pair => pair.Value?.ToString() ?? "").ToList()
                : [];
            entries.Enqueue(new CapturedEvent(category, logLevel, formatter(state, exception), properties, exception?.ToString()));
        }
    }
}

/// <summary>One log event.</summary>
internal sealed record CapturedEvent(string Category, LogLevel Level, string Message, IReadOnlyList<string> Properties, string? Exception)
{
    /// <summary>The message, every property and the exception, each a text to search.</summary>
    public IEnumerable<string> Texts => Properties.Append(Message).Append(Exception ?? "");
}
