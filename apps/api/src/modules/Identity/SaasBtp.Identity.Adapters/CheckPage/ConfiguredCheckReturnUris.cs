using Microsoft.Extensions.Configuration;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.CheckPage;

/// <summary>
/// The check page's return URIs (#317; ADR-ARCH-059 decision 7), read from the configuration at each call, so that
/// the host starts without them: the entries of <c>CheckPage:ReturnUris</c>, each a <c>ClientId</c> and a <c>Uri</c>.
/// A <c>Uri</c> is an absolute https URI without a fragment, written in printable ASCII, so that it is sent in a
/// <c>Location</c> header as written. An entry on a client's OAuth redirect URI, <c>Identity:FieldClient:RedirectUri</c>
/// or <c>Identity:WebClient:RedirectUri</c>, is left out: the token is returned to a return URI other than the OAuth
/// redirect URI (ADR-ARCH-059 decision 7). Since the host registers each redirect URI parsed
/// (<c>FieldClient.TryReadRedirectUri</c>, <c>WebClient.TryReadRedirectUri</c>), the two are compared parsed, on their
/// origin and their path, whatever the case, a default port, the white space around the setting, a query or a
/// trailing slash (<see cref="RedirectUriMatch"/>): an entry with the same origin and path as a redirect URI is left
/// out. A redirect URI the store still holds without its settings is compared by <see cref="CheckPageHandler"/>.
/// </summary>
internal sealed class ConfiguredCheckReturnUris(IConfiguration configuration) : ICheckReturnUris
{
    /// <summary>The OAuth redirect URIs' settings, the host's (ADR-ARCH-059 decisions 5 and 6).</summary>
    private static readonly string[] RedirectUriSettings = ["Identity:FieldClient:RedirectUri", "Identity:WebClient:RedirectUri"];

    /// <inheritdoc />
    public CheckReturnUris? Read()
    {
        var redirectUris = RedirectUriSettings.Select(setting => configuration[setting]).ToList();
        var accepted = new List<CheckReturnUri>();
        var redirectUriGiven = false;
        foreach (var entry in configuration.GetSection(CheckReturnUris.Setting).GetChildren())
        {
            var clientId = entry["ClientId"];
            var uri = entry["Uri"];
            if (string.IsNullOrWhiteSpace(clientId) || !IsReturnUri(uri))
                return null;

            if (RedirectUriMatch.IsOnAny(new Uri(uri, UriKind.Absolute), redirectUris))
                redirectUriGiven = true;
            else
                accepted.Add(new CheckReturnUri(clientId, uri));
        }

        return new CheckReturnUris(accepted, redirectUriGiven);
    }

    /// <summary>Whether <paramref name="value"/> is an absolute https URI without a fragment, in printable ASCII.</summary>
    private static bool IsReturnUri([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value) =>
        value is { Length: > 0 }
        && value.All(character => character is > ' ' and < '\u007f')
        && !value.Contains('#', StringComparison.Ordinal)
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps;
}
