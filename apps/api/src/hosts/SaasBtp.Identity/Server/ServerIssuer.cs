namespace SaasBtp.Identity.Server;

/// <summary>
/// The issuer of this host's tokens, the one value it states and accepts (ADR-ARCH-043 decision 1.1, "the
/// identity service's URL for the environment"; ADR-ARCH-057 decision 3, "the identity host's own"; #274).
/// </summary>
/// <remarks>
/// It is the host's <c>https</c> origin, <c>Messages__IdentityOrigin</c>, which the Identity module checks when
/// the host starts and requires in Production. With that setting unset, possible outside Production only, it is
/// <see cref="Local"/>. It is never the address of the request, which OpenIddict states when it is given no
/// issuer: a token would then be accepted or refused by the host name each request happens to use.
/// </remarks>
internal static class ServerIssuer
{
    /// <summary>The setting that holds the host's origin.</summary>
    public const string Setting = "Messages:IdentityOrigin";

    /// <summary>The issuer of a host with no origin configured.</summary>
    public static readonly Uri Local = new("http://localhost/");

    /// <summary>
    /// The issuer <paramref name="configuration"/> gives. A value that is no absolute URI is left to the
    /// module's own check, which refuses the start and names the setting.
    /// </summary>
    public static Uri Read(IConfiguration configuration) =>
        Uri.TryCreate(configuration[Setting], UriKind.Absolute, out var origin) ? origin : Local;
}
