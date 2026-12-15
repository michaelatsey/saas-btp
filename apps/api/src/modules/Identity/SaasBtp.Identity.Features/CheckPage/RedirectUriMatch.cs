namespace SaasBtp.Identity.Features.CheckPage;

/// <summary>
/// Whether a return URI is on an OAuth redirect URI (#317; ADR-ARCH-059 decision 7), the two compared parsed, as the
/// host registers a redirect URI: on their origin and their path, whatever the case, a default port, a query or a
/// trailing slash.
/// </summary>
internal static class RedirectUriMatch
{
    /// <summary>
    /// Whether <paramref name="left"/> and <paramref name="right"/> have the same origin (scheme, host and port, the
    /// default port explicit or not) and the same path, without regard to case or to a trailing slash.
    /// </summary>
    public static bool SameOriginAndPath(Uri left, Uri right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return string.Equals(Origin(left), Origin(right), StringComparison.OrdinalIgnoreCase)
               && string.Equals(left.AbsolutePath.TrimEnd('/'), right.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether <paramref name="returnUri"/> is on one of <paramref name="redirectUris"/>, each parsed, one that is not an absolute URI skipped.</summary>
    public static bool IsOnAny(Uri returnUri, IEnumerable<string?> redirectUris) =>
        redirectUris.Any(redirect => Uri.TryCreate(redirect, UriKind.Absolute, out var parsed) && SameOriginAndPath(parsed, returnUri));

    private static string Origin(Uri uri) => uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
}
