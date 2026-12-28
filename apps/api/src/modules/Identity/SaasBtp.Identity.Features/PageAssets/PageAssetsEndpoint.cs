using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace SaasBtp.Identity.Features.PageAssets;

/// <summary>
/// The stylesheet and the icon of the identity host's pages (ADR-ARCH-091): anonymous, unversioned and absent from the OpenAPI
/// document. Constants of the module, they read no setting and no database. A browser asks again each time, with the entity tag it
/// holds, so that a page never shows with an earlier deployment's stylesheet, and gets 304 while nothing changed.
/// </summary>
internal static class PageAssetsEndpoint
{
    private static readonly EntityTagHeaderValue StylesheetTag = TagOf(PageStylesheet.Bytes);

    private static readonly EntityTagHeaderValue IconTag = TagOf(PageIcon.Bytes);

    public static IEndpointRouteBuilder MapAssets(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(PageStylesheet.Path, (HttpContext context) => Answer(context, PageStylesheet.Bytes, "text/css; charset=utf-8", StylesheetTag))
            .AllowAnonymous().ExcludeFromDescription();
        endpoints.MapGet(PageIcon.Path, (HttpContext context) => Answer(context, PageIcon.Bytes, "image/svg+xml", IconTag))
            .AllowAnonymous().ExcludeFromDescription();
        return endpoints;
    }

    private static IResult Answer(HttpContext context, byte[] content, string type, EntityTagHeaderValue tag)
    {
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Bytes(content, type, entityTag: tag);
    }

    private static EntityTagHeaderValue TagOf(byte[] content) => new($"\"{Convert.ToHexStringLower(SHA256.HashData(content))}\"");
}
