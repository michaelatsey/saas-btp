using Microsoft.AspNetCore.Http;

namespace SaasBtp.Identity.Features;

/// <summary>
/// The headers of every answer of the two surfaces that load a script of their own (ADR-ARCH-074 decision 7,
/// ADR-ARCH-080): the operator console and the stop page.
/// </summary>
internal static class HardenedEndpoint
{
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

    /// <summary>Sets them: no store, the surface's own script only, no referrer and no sniffing.</summary>
    public static void Harden(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var headers = response.Headers;
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers["Referrer-Policy"] = "no-referrer";
        headers.XContentTypeOptions = "nosniff";
    }
}
