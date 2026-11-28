using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using SaasBtp.Identity.Adapters;

var builder = WebApplication.CreateBuilder(args);

// Structured logs (ADR-ARCH-018 decision 7): one JSON object per line, UTC timestamps, and the
// scopes that carry the TraceId and SpanId of the request.
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "O";
});

builder.Services.AddOpenApi("v1");

// Readiness reports the host's dependencies (ADR-ARCH-018 decision 6). The host has none yet: the
// database check comes with the Identity context's database (#259), tagged ReadinessTag.
builder.Services.AddHealthChecks();

// The Identity module, through its entry point, called by type (ADR-ARCH-034 §2). This host calls
// no other module, and no other host calls the Identity module (ADR-ARCH-058).
builder.Services.AddIdentityModule(builder.Configuration);

var app = builder.Build();

// One route group per major (ADR-ARCH-018 decision 2); its name selects the OpenAPI document it
// belongs to.
var v1 = app.MapGroup("/api/v1").WithGroupName("v1");

v1.MapIdentityEndpoints();

// Health endpoints are unversioned, anonymous and absent from the OpenAPI document.
const string ReadinessTag = "ready";
var liveness = new HealthCheckOptions { Predicate = _ => false };
var readiness = new HealthCheckOptions { Predicate = registration => registration.Tags.Contains(ReadinessTag) };

app.MapHealthChecks("/health/live", liveness)
    .AllowAnonymous()
    .ExcludeFromDescription();

app.MapHealthChecks("/health/ready", readiness)
    .AllowAnonymous()
    .ExcludeFromDescription();

app.Run();
