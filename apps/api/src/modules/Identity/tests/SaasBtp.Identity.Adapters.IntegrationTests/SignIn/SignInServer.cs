using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Adapters.SignIn;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.SignIn.WithCode;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// The collection of every test that writes an authorization code, or runs the job that revokes the
/// authorizations whose code expired: the job reads every code of the shared database.
/// </summary>
[CollectionDefinition(Name)]
public sealed class AuthorizationCodes
{
    public const string Name = "Authorization codes";
}

/// <summary>
/// The module's sign-in through OpenIddict's real server, in process, on the migrated database: what the
/// identity host's tests cannot reach, since the module's types are internal (ADR-ARCH-034 decision 2).
/// </summary>
/// <remarks>
/// <para>
/// It runs the real <c>AddIdentityModule</c>, OpenIddict's server with what the flow needs and no more,
/// and two pass-throughs: the authorization endpoint's stands for the sign-in pages and calls
/// <see cref="AuthorizationSignIn"/> with the contact, the code and the answer a test gives in headers; the
/// token endpoint's signs the code's or the refresh token's principal in unchanged. It shows nothing of the host's own settings
/// (audience, lifetimes, certificates, scopes removed): <c>SaasBtp.Identity.IntegrationTests</c> does.
/// </para>
/// <para>
/// Both endpoints run in a unit of work as the host's <c>OpenIddictUnitOfWorkMiddleware</c> runs them,
/// which it mirrors since that type is the host's: around authentication, where OpenIddict handles its
/// endpoints, the answer kept in a buffer until the commit; on an exception the transaction rolls back and
/// the answer is an empty 500, as the server gives one. <see cref="BeforeCommit"/> runs last in that unit
/// of work, once OpenIddict has written its rows and its answer.
/// </para>
/// <para>
/// The scheduler's hosted service is removed: advancing the clock runs no job. The clock starts in 2050,
/// so that no other test's job, on a clock near now, sees a code of these tests as expired; a test on a
/// database of its own may start it elsewhere (<see cref="PrunedReuseTests"/>).
/// </para>
/// </remarks>
internal sealed class SignInServer : IAsyncDisposable
{
    public const string ClientId = "module-sign-in-tests";

    public const string RedirectUri = "https://field.example.test/sign-in/callback";

    public const string AuthorizationPath = "/connect/authorize";

    public const string TokenPath = "/connect/token";

    private const string ContactHeader = "X-Test-Contact";

    private const string CodeHeader = "X-Test-Code";

    private const string AnswerHeader = "X-Test-Answer";

    private static readonly DateTimeOffset Epoch = new(2050, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private static int _started;

    private readonly WebApplication _app;

    private readonly string _connectionString;

    private SignInServer(WebApplication app, FakeTimeProvider clock, string connectionString)
    {
        _app = app;
        _connectionString = connectionString;
        Clock = clock;
        ApplicationName = OpenIddictStores.Rows.ApplicationName(connectionString);
    }

    /// <summary>The clock of OpenIddict's server and of the module: a day after the previous server's start, unless the test gave its start.</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>The name of this server's sessions in <c>pg_stat_activity</c>.</summary>
    public string ApplicationName { get; }

    /// <summary>Runs with the endpoint's path, last in its unit of work, before the commit.</summary>
    public Func<string, Task>? BeforeCommit { get; set; }

    /// <summary>Runs once <see cref="AuthorizationSignIn"/> has completed a sign-in, before OpenIddict writes its code.</summary>
    public Func<Task>? Completed { get; set; }

    public static async Task<SignInServer> StartAsync(
        IdentityDatabase database, Action<IServiceCollection>? configure = null, ILoggerProvider? logs = null, DateTimeOffset? start = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = OpenIddictStores.Rows.Named(database, "sign-in-server");
        var clock = new FakeTimeProvider(start ?? Epoch.AddDays(Interlocked.Increment(ref _started)));

        // Staging, as PruneDeadlockRequestTests: outside Production, whose delivery settings the module
        // requires, and outside Development, which adds an exception page the deployed host has not.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Staging" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (logs is not null)
            builder.Logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace).AddFilter("OpenIddict", LogLevel.Debug);
        builder.Configuration.AddConfiguration(ModuleServices.Configuration(connectionString));
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddIdentityModule(builder.Configuration);
        builder.Services.Remove(builder.Services.Single(service => service.ImplementationType == typeof(Scheduler)));
        builder.Services.AddOpenIddict().AddServer(options =>
        {
            options.SetAuthorizationEndpointUris(AuthorizationPath.TrimStart('/'))
                .SetTokenEndpointUris(TokenPath.TrimStart('/'))
                .AllowAuthorizationCodeFlow()
                .AllowRefreshTokenFlow()
                .RegisterScopes(Scopes.OfflineAccess, "api", "identity", "sync")
                .DisableAccessTokenEncryption()
                .AddEphemeralSigningKey(SecurityAlgorithms.EcdsaSha256)
                .AddEphemeralEncryptionKey();
            options.UseAspNetCore()
                .EnableAuthorizationEndpointPassthrough()
                .EnableTokenEndpointPassthrough()
                .DisableTransportSecurityRequirement();
        });
        configure?.Invoke(builder.Services);

        var app = builder.Build();
        var server = new SignInServer(app, clock, connectionString);
        app.Use(server.InUnitOfWorkAsync);
        app.UseAuthentication();
        app.MapGet(AuthorizationPath, server.AuthorizeAsync);
        app.MapPost(TokenPath, ExchangeAsync);
        await app.StartAsync(cancellationToken);
        await server.WriteClientAsync();

        return server;
    }

    /// <summary>The module's services, a scope of their own in one unit of work.</summary>
    public async Task<T> InUnitOfWorkAsync<T>(Func<IServiceProvider, Task<T>> operation)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
            static (state, _) => state.operation(state.services),
            (operation, services: scope.ServiceProvider),
            TestContext.Current.CancellationToken);
    }

    /// <summary>Records a code for <paramref name="contact"/> now, as a code request does, and returns its digits.</summary>
    public Task<string> SendCodeAsync(string contact) => InUnitOfWorkAsync(async services =>
    {
        var read = services.GetRequiredService<ContactReader>().Read(contact).Value;
        var challenge = await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(read, TestContext.Current.CancellationToken);
        var sent = Assert.IsType<IssueCodeOutcome.Sent>(services.GetRequiredService<IssueCodeHandler>().Handle(challenge));
        await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);
        return sent.Code.Value;
    });

    /// <summary>One authorization request of the client, completed or answered by the module's sign-in.</summary>
    public async Task<AuthorizationAnswer> AuthorizeAsync(
        string contact, string code, CreationAnswer answer = CreationAnswer.None, string scope = "offline_access api identity sync")
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var state = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["scope"] = scope,
            ["state"] = state,
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthorizationPath + QueryString.Create(query));
        request.Headers.Add(ContactHeader, contact);
        request.Headers.Add(CodeHeader, code);
        request.Headers.Add(AnswerHeader, answer.ToString());
        using var client = _app.GetTestClient();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return new AuthorizationAnswer(response.StatusCode, response.Headers.Location, body, state, verifier);
    }

    /// <summary>Signs in with a fresh code for <paramref name="contact"/> and returns the completed request's answer.</summary>
    public async Task<AuthorizationAnswer> SignInAsync(string contact, CreationAnswer answer = CreationAnswer.None)
    {
        var signedIn = await AuthorizeAsync(contact, await SendCodeAsync(contact), answer);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.Status);
        return signedIn;
    }

    /// <summary>Exchanges <paramref name="code"/>, with <paramref name="verifier"/> unless it is null.</summary>
    public async Task<TokenAnswer> ExchangeAsync(string code, string? verifier)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["code"] = code,
        };
        if (verifier is not null)
            form["code_verifier"] = verifier;

        return await TokenAsync(form);
    }

    /// <summary>Refreshes with <paramref name="refreshToken"/>, for <paramref name="scope"/> when given.</summary>
    public Task<TokenAnswer> RefreshAsync(string refreshToken, string? scope = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
        };
        if (scope is not null)
            form["scope"] = scope;

        return TokenAsync(form);
    }

    /// <summary>
    /// Stops the server and closes its pool: each server has one of its own, whose idle connections would
    /// otherwise stay open and count against the shared database's limit for the tests that follow.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private async Task<TokenAnswer> TokenAsync(Dictionary<string, string> form)
    {
        using var client = _app.GetTestClient();
        using var content = new FormUrlEncodedContent(form);
        using var response = await client.PostAsync(new Uri(TokenPath, UriKind.Relative), content, TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        return new TokenAnswer(response.StatusCode, document.RootElement.Clone());
    }

    private static async Task ExchangeAsync(HttpContext context)
    {
        var presented = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        await context.SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, presented.Principal!);
    }

    private async Task AuthorizeAsync(HttpContext context)
    {
        var request = context.GetOpenIddictServerRequest()!;
        var result = await context.RequestServices.GetRequiredService<AuthorizationSignIn>().SignInAsync(
            request,
            context.Request.Headers[ContactHeader],
            context.Request.Headers[CodeHeader],
            Enum.Parse<CreationAnswer>(context.Request.Headers[AnswerHeader]!),
            null,
            context.RequestAborted);

        // A creation ends its flow at once, in the same request, as « Plus tard » on the sign-in pages ends it
        // in a later one (#319, ADR-ARCH-073): the creation authorization revoked, the session's created.
        var principal = result switch
        {
            AuthorizationSignInResult.Completed completed => completed.Principal,
            AuthorizationSignInResult.Created created => await context.RequestServices.GetRequiredService<AuthorizationSignIn>()
                .CompleteCreationAsync(request, created.Person, context.RequestAborted)
                ?? throw new InvalidOperationException("A creation authorization created in this request is not open."),
            _ => null,
        };
        if (principal is not null)
        {
            if (Completed is { } hook)
                await hook();
            await context.SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, principal);
            return;
        }

        await context.Response.WriteAsync(Assert.IsType<AuthorizationSignInResult.Answered>(result).Outcome.GetType().Name, context.RequestAborted);
    }

    private async Task InUnitOfWorkAsync(HttpContext context, RequestDelegate next)
    {
        var client = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await context.RequestServices.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                async (path, _) =>
                {
                    await next(context);
                    if (BeforeCommit is { } hook)
                        await hook(path);
                },
                context.Request.Path.Value!,
                context.RequestAborted);
        }
        catch (Exception exception)
        {
            Failed = exception;
            context.Response.Body = client;
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return;
        }

        context.Response.Body = client;
        buffer.Position = 0;
        await buffer.CopyToAsync(client, context.RequestAborted);
    }

    /// <summary>The last exception a request ended with.</summary>
    public Exception? Failed { get; private set; }

    private Task<bool> WriteClientAsync() => InUnitOfWorkAsync(async services =>
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        if (await applications.FindByClientIdAsync(ClientId, cancellationToken) is not null)
            return false;

        var descriptor = new OpenIddictApplicationDescriptor { ClientId = ClientId, ClientType = ClientTypes.Public };
        descriptor.RedirectUris.Add(new Uri(RedirectUri));
        descriptor.Permissions.UnionWith(
        [
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
            Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + "api", Permissions.Prefixes.Scope + "identity", Permissions.Prefixes.Scope + "sync",
        ]);
        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        await applications.CreateAsync(descriptor, cancellationToken);
        return true;
    });
}

/// <summary>The answer to an authorization request: a redirect with a code, or the outcome the test page writes.</summary>
internal sealed record AuthorizationAnswer(HttpStatusCode Status, Uri? Location, string Body, string State, string Verifier)
{
    /// <summary>The redirect's query.</summary>
    public IReadOnlyDictionary<string, string> Query =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(Location!.Query).ToDictionary(pair => pair.Key, pair => pair.Value.ToString());

    /// <summary>The authorization code.</summary>
    public string Code => Query["code"];
}

/// <summary>The token endpoint's answer, tokens or an OAuth 2.0 error.</summary>
internal sealed record TokenAnswer(HttpStatusCode Status, JsonElement Body)
{
    public string AccessToken => Text("access_token")!;

    public string RefreshToken => Text("refresh_token")!;

    public string? Error => Text("error");

    public string? Description => Text("error_description");

    public JsonWebToken ReadAccessToken() => new(AccessToken);

    /// <summary>OAuth 2.0's error answer (RFC 6749 §5.2), with no token.</summary>
    public void AssertRefused(string error)
    {
        Assert.Equal(HttpStatusCode.BadRequest, Status);
        Assert.Equal(error, Error);
        Assert.Null(Text("access_token"));
        Assert.Null(Text("refresh_token"));
    }

    private string? Text(string name) => Body.TryGetProperty(name, out var value) ? value.GetString() : null;
}
