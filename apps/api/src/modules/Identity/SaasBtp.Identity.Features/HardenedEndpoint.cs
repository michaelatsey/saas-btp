using System.Text;
using Microsoft.AspNetCore.Http;

namespace SaasBtp.Identity.Features;

/// <summary>
/// The headers of every answer of the operator console, of the stop page, whose one script is the host's own (ADR-ARCH-074
/// decision 7, ADR-ARCH-080), and of the assisted requester's page, which loads none (#286); and the bounded reading of their bodies.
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

    /// <summary>The body as text, or null past <paramref name="max"/> bytes.</summary>
    public static async Task<string?> ReadBodyAsync(HttpRequest request, int max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ContentLength > max)
            return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
