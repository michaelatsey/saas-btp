using SaasBtp.Identity.Features.CheckPage;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The return URIs of the Turnstile check page (#317; ADR-ARCH-059 decision 7), settings of the identity host, not
/// secrets: <c>CheckPage:ReturnUris:&lt;n&gt;:ClientId</c> and <c>CheckPage:ReturnUris:&lt;n&gt;:Uri</c>, one entry per
/// return URI, each naming its client. Its adapter reads them at each call, so that the host starts without them.
/// </summary>
internal interface ICheckReturnUris
{
    /// <summary>The configured return URIs, or null when an entry breaks <see cref="CheckReturnUris.Rule"/>.</summary>
    CheckReturnUris? Read();
}

/// <summary>A return URI configured for a client, as written in the settings.</summary>
/// <param name="ClientId">The client it is configured for.</param>
/// <param name="Uri">The return URI, compared exactly.</param>
internal sealed record CheckReturnUri(string ClientId, string Uri);

/// <summary>The check page's return URIs.</summary>
/// <param name="Accepted">The entries the page may return a token to.</param>
/// <param name="RedirectUriGiven">
/// Whether an entry was left out because its URI is a client's OAuth redirect URI, which is never a return URI
/// (ADR-ARCH-059 decision 7: "a return URI of the client other than its OAuth redirect URI").
/// </param>
internal sealed record CheckReturnUris(IReadOnlyList<CheckReturnUri> Accepted, bool RedirectUriGiven)
{
    /// <summary>The setting's name, named in the log, never its value.</summary>
    public const string Setting = "CheckPage:ReturnUris";

    /// <summary>What a valid entry is.</summary>
    public const string Rule =
        "Each entry of " + Setting + " has a ClientId and a Uri: an absolute https URI without a fragment, written in printable ASCII.";
}

/// <summary>
/// The check page's rendering (#317): the HTML document of <see cref="CheckPageAnswer.Page"/>. Its adapter renders
/// the Razor component of the module's Pages project (ADR-ARCH-071), each value encoded.
/// </summary>
internal interface ICheckPageRenderer
{
    /// <summary>The document of <paramref name="page"/>, whose form posts to <paramref name="action"/>.</summary>
    Task<string> RenderAsync(CheckPageAnswer.Page page, string action);
}

/// <summary>
/// The OAuth redirect URIs the store holds (#317; ADR-ARCH-059 decision 7): every client's, as written. A client an
/// earlier start wrote stays in the store once its settings are removed, its redirect URI still effective, so the
/// settings alone do not name every redirect URI. With no database, there is no store and none.
/// </summary>
internal interface IStoredRedirectUris
{
    /// <summary>Every redirect URI of every client in the store.</summary>
    Task<IReadOnlyList<string>> ReadAsync(CancellationToken cancellationToken);
}
