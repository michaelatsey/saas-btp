namespace SaasBtp.Identity.Adapters.Turnstile;

/// <summary>
/// The identity host's Turnstile settings (ADR-ARCH-055 decision 1, ADR-ARCH-059 decision 7), from the
/// <c>saas-btp-identity</c> Doppler project in a deployment: <c>Turnstile__SecretKey</c>, a secret, also
/// kept in Bitwarden, and <c>Turnstile__Hostname</c>, the identity host's own hostname, on which the
/// sign-in pages and the check page serve the one widget of the environment. Read and validated when the
/// verifier is first resolved, never at start, so that the host starts with no setting.
/// </summary>
internal sealed class TurnstileOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Turnstile";

    /// <summary>The widget's secret key, sent to Siteverify as <c>secret</c>.</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>The hostname Siteverify's answer must name: the identity host's own.</summary>
    public string Hostname { get; set; } = string.Empty;

    /// <summary>
    /// How long one Siteverify attempt may take before it counts as failed. ADR-ARCH-055 decision 1 states
    /// "after a timeout" without a value; 5 s, as the connect timeout of Cloudflare's own sample, so two
    /// attempts end within about 10 s. Not bound from configuration; the tests shorten it.
    /// </summary>
    internal TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether both settings are usable: a secret, and a hostname read as a DNS name.</summary>
    internal bool IsValid() =>
        !string.IsNullOrWhiteSpace(SecretKey)
        && Uri.CheckHostName(Hostname) == UriHostNameType.Dns;
}
