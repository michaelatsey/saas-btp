using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.CheckPage;

/// <summary>
/// The Turnstile check page's decision (#317; ADR-ARCH-059 decisions 7 and 14): a client opens the page for a code
/// proving a new contact while signed in, the person passes the widget, and the page returns the token in the
/// fragment of a return URI configured for that client. The pair of the client and its return URI is compared
/// exactly, ordinal, as written in the settings and with no normalisation, on the opening and again on the post:
/// any other pair is refused, receiving nothing. A pair whose return URI is on an OAuth redirect URI is refused too:
/// one of the settings is left out of the pair's list, and one the store still holds, its settings removed, is
/// refused here (ADR-ARCH-059 decision 7). The page does not verify the token, which Siteverify accepts once:
/// <c>POST /api/v1/me/codes</c> verifies it (#276).
/// </summary>
internal sealed partial class CheckPageHandler(
    ICheckReturnUris returnUris, IStoredRedirectUris storedRedirectUris, ITurnstileWidget widget, ILogger<CheckPageHandler> logger)
{
    /// <summary>The longest token Siteverify accepts (Cloudflare, "Server-side validation": "Maximum length: 2048 characters").</summary>
    public const int MaxTokenLength = 2048;

    /// <summary>The fragment's parameter that carries the token.</summary>
    public const string FragmentToken = "token";

    /// <summary>Answers one request to the page.</summary>
    /// <param name="request">The request's fields: the query of a GET, the form of a POST.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>The answer: refused, the page, the return, or failed.</returns>
    public async Task<CheckPageAnswer> HandleAsync(CheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (returnUris.Read() is not { } configured)
        {
            Invalid(logger, CheckReturnUris.Setting);
            return CheckPageAnswer.Failed.Instance;
        }

        if (configured.RedirectUriGiven)
            RedirectUriGiven(logger, CheckReturnUris.Setting);

        if (request.ClientId is not { } clientId || request.ReturnUri is not { } returnUri
            || !configured.Accepted.Any(entry => string.Equals(entry.ClientId, clientId, StringComparison.Ordinal)
                                                 && string.Equals(entry.Uri, returnUri, StringComparison.Ordinal)))
        {
            return CheckPageAnswer.Refused.Instance;
        }

        if (RedirectUriMatch.IsOnAny(new Uri(returnUri, UriKind.Absolute), await storedRedirectUris.ReadAsync(cancellationToken).ConfigureAwait(false)))
        {
            StoredRedirectUriRefused(logger, CheckReturnUris.Setting);
            return CheckPageAnswer.Refused.Instance;
        }

        if (request.IsPost && request.Token is { Length: > 0 and <= MaxTokenLength } token)
            return new CheckPageAnswer.Return($"{returnUri}#{FragmentToken}={Uri.EscapeDataString(token)}");

        if (widget.SiteKey is not { Length: > 0 } siteKey)
        {
            Unset(logger, "Turnstile:SiteKey");
            return CheckPageAnswer.Failed.Instance;
        }

        return new CheckPageAnswer.Page(clientId, returnUri, siteKey, CheckFailed: request.IsPost);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Check page not answered: the setting {Setting} is not set")]
    private static partial void Unset(ILogger logger, string setting);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Check page not answered: the setting {Setting} is not valid")]
    private static partial void Invalid(ILogger logger, string setting);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Check page: a return URI of the setting {Setting} is an OAuth redirect URI and is never accepted")]
    private static partial void RedirectUriGiven(ILogger logger, string setting);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Check page: a return URI of the setting {Setting} is an OAuth redirect URI held in the store and is never accepted")]
    private static partial void StoredRedirectUriRefused(ILogger logger, string setting);
}

/// <summary>One request to the check page.</summary>
/// <param name="IsPost">Whether the form was posted.</param>
/// <param name="ClientId">The client, when given once.</param>
/// <param name="ReturnUri">The return URI, when given once.</param>
/// <param name="Token">The widget's token, posted once, or null.</param>
internal sealed record CheckRequest(bool IsPost, string? ClientId, string? ReturnUri, string? Token);

/// <summary>What the check page answers.</summary>
internal abstract record CheckPageAnswer
{
    private CheckPageAnswer()
    {
    }

    /// <summary>The pair is not configured: refused, with nothing returned.</summary>
    internal sealed record Refused : CheckPageAnswer
    {
        public static readonly Refused Instance = new();

        private Refused()
        {
        }
    }

    /// <summary>A setting is missing or invalid: logged, and answered with no detail.</summary>
    internal sealed record Failed : CheckPageAnswer
    {
        public static readonly Failed Instance = new();

        private Failed()
        {
        }
    }

    /// <summary>The page with the widget, its form carrying the pair.</summary>
    /// <param name="ClientId">The client.</param>
    /// <param name="ReturnUri">The configured return URI.</param>
    /// <param name="SiteKey">The widget's site key.</param>
    /// <param name="CheckFailed">Whether the form was posted without a usable token.</param>
    internal sealed record Page(string ClientId, string ReturnUri, string SiteKey, bool CheckFailed) : CheckPageAnswer;

    /// <summary>The token returned: <paramref name="Location"/> is the return URI with the token in its fragment.</summary>
    internal sealed record Return(string Location) : CheckPageAnswer;
}
