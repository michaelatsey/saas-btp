// The maintainer's creation of an operator account (ADR-ARCH-074 decision 5): `create-operator <display name>`
// builds the host's services, creates the account, writes its enrolment link to the terminal and serves nothing.
// The command and its operand are kept out of the configuration, which reads the other arguments. The command
// without its operand serves nothing either: it says how to run it and exits 1.
if (args is ["create-operator"])
{
    await Console.Error.WriteLineAsync("Usage: create-operator \"<display name>\"");
    return 1;
}

var createOperator = args is ["create-operator", var operatorName, ..] ? operatorName : null;
if (createOperator is not null)
    args = args[2..];

var builder = WebApplication.CreateBuilder(args);

// Structured logs (ADR-ARCH-018 decision 7): one JSON object per line, UTC timestamps, and the
// scopes that carry the TraceId and SpanId of the request.
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "O";
});

// OpenIddict writes raw tokens at Trace: no configured level reaches it (TokenLogFloor).
builder.Services.AddTokenLogFloor();

// Every 429 describes its Retry-After header (TooManyAttemptsRetryAfterHeader).
builder.Services.AddOpenApi("v1", options => options.AddOperationTransformer(TooManyAttemptsRetryAfterHeader.TransformAsync));

// Readiness reports the host's dependencies (ADR-ARCH-018 decision 6): the database the Identity
// context connects to, the field client and, once configured, the web client in the store (#271, #320), and, outside
// Development, certificates rather than ephemeral keys (#271). The database check reads its connection string when it runs, so that
// the host starts without one (decision 5).
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>(
        DatabaseHealthCheck.Name,
        tags: [DatabaseHealthCheck.ReadinessTag],
        timeout: DatabaseHealthCheck.Timeout)
    .AddCheck<FieldClientHealthCheck>(FieldClientHealthCheck.Name, tags: [DatabaseHealthCheck.ReadinessTag])
    .AddCheck<WebClientHealthCheck>(WebClientHealthCheck.Name, tags: [DatabaseHealthCheck.ReadinessTag])
    .AddCheck<ServerKeysHealthCheck>(ServerKeysHealthCheck.Name, tags: [DatabaseHealthCheck.ReadinessTag]);

// The Identity module, OpenIddict's server, registered on this host (ADR-ARCH-058 decision 2), and its
// two clients, the field client and the web client, each written to the store once the host has started. None of them is registered when the
// host runs to generate its OpenAPI document, which needs no certificate, secret or database
// (ADR-ARCH-057 decision 9: the stores, the delivery adapters, Turnstile and the scheduler, which the
// module registers with its stores, are skipped then); the clients are written only when the module has a
// database to write them to.
var withServer = !OpenIddictServer.IsDocumentGeneration;
builder.Services.AddSingleton<FieldClientState>();
builder.Services.AddSingleton<WebClientState>();
if (withServer)
{
    // The Identity module reads the host's environment from the configuration's `environment` key, the
    // entry point taking nothing else (ADR-ARCH-034 §2). An application configuration source (an
    // unprefixed ENVIRONMENT variable, a settings file) can set that key apart from the host's own
    // environment, so the host refuses to start when the two differ, comparing them as it compares
    // environments, without regard to case (#264, diff review D2).
    var configuredEnvironment = builder.Configuration[HostDefaults.EnvironmentKey] is { Length: > 0 } name
        ? name
        : Environments.Production;
    if (!string.Equals(configuredEnvironment, builder.Environment.EnvironmentName, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            $"The configuration names the environment {configuredEnvironment}, but the host runs in {builder.Environment.EnvironmentName}: remove the configuration's 'environment' value, or make it the host's.");
    }

    // The Identity module, through its entry point, called by type (ADR-ARCH-034 §2), and not during
    // document generation either (ADR-ARCH-057 decision 9). This host calls no other module, and no
    // other host calls the Identity module (ADR-ARCH-058).
    builder.Services.AddIdentityModule(builder.Configuration);
    builder.Services.AddOpenIddictServer(builder.Configuration, builder.Environment);

    // The person's access tokens and the fallback policy (ADR-ARCH-057 decision 3, #274): every endpoint
    // requires a signed-in person unless it declares itself anonymous.
    builder.Services.AddPersonAuthentication();

    // The client's address and scheme behind the proxy (ADR-ARCH-084, ADR-ARCH-085): X-Forwarded-For and
    // X-Forwarded-Proto read from the proxy ClientAddress__KnownProxy names only, one hop; required outside Development.
    builder.Services.AddClientAddress(builder.Environment);
    if (builder.Services.Any(service => service.ServiceType == typeof(ITransactionalUnitOfWork)))
    {
        builder.Services.AddHostedService<FieldClientRegistration>();
        builder.Services.AddHostedService<WebClientRegistration>();
    }
}

builder.Services.TryAddSingleton(new ServerKeys(Ephemeral: false));

var app = builder.Build();

if (createOperator is not null)
{
    if (!withServer || !builder.Services.Any(service => service.ServiceType == typeof(ITransactionalUnitOfWork)))
    {
        await Console.Error.WriteLineAsync("create-operator needs the identity host's database: set ConnectionStrings__SaasBtp.");
        return 1;
    }

    try
    {
        await Console.Out.WriteLineAsync(await IdentityModule.CreateOperatorAsync(app.Services, createOperator));
        return 0;
    }
    // A Messages group set but not valid is refused when first read, since the host never starts here: the rule's
    // text, which holds no value, goes to the standard error as the other refusals do.
    catch (Exception refused) when (refused is ArgumentException or InvalidOperationException or Microsoft.Extensions.Options.OptionsValidationException)
    {
        await Console.Error.WriteLineAsync(refused.Message);
        return 1;
    }
}

// The client's address is settled first, before anything reads it (ClientAddressSetup). OpenIddict
// handles its endpoints inside the authentication middleware, so the unit of work of its authorization
// and token requests is opened before it (OpenIddictUnitOfWorkMiddleware). The person's scheme runs in the
// authorization middleware, no scheme being the default: by then OpenIddict has answered its own endpoints.
if (withServer)
{
    app.UseClientAddress();
    app.UseMiddleware<OpenIddictUnitOfWorkMiddleware>();
    app.UseAuthentication();
    app.UseAuthorization();
}

// The module maps one route group per major (ADR-ARCH-018 decision 2), whose name selects the OpenAPI
// document it belongs to, and the sign-in pages in the pass-through of OpenIddict's authorization
// endpoint, unversioned and absent from the document (#318).
app.MapIdentityEndpoints();

// OpenIddict's endpoints, unversioned and absent from the OpenAPI document, mapped when its server is
// registered.
if (withServer)
{
    app.MapTokenEndpoint();
    app.MapAnonymousServerEndpoints();
}

// Health endpoints are unversioned, anonymous and absent from the OpenAPI document.
var liveness = new HealthCheckOptions { Predicate = _ => false };
var readiness = new HealthCheckOptions { Predicate = registration => registration.Tags.Contains(DatabaseHealthCheck.ReadinessTag) };

app.MapHealthChecks("/health/live", liveness)
    .AllowAnonymous()
    .ExcludeFromDescription();

app.MapHealthChecks("/health/ready", readiness)
    .AllowAnonymous()
    .ExcludeFromDescription();

app.Run();
return 0;
