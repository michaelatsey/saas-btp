using Microsoft.Extensions.Configuration;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// The Turnstile widget's site key, <c>Turnstile:SiteKey</c>, not a secret (#318; ADR-ARCH-059 decision 7):
/// the public key of the environment's one widget, whose secret key the verifier reads. Read at each use, so
/// that a host without it starts and its pages answer 500.
/// </summary>
internal sealed class TurnstileWidget(IConfiguration configuration) : ITurnstileWidget
{
    /// <summary>The setting's name.</summary>
    public const string Setting = "Turnstile:SiteKey";

    /// <inheritdoc />
    public string? SiteKey => configuration[Setting] is { } key && !string.IsNullOrWhiteSpace(key) ? key.Trim() : null;
}
