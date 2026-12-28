using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.Pages;

namespace SaasBtp.Identity.Features.CheckPage;

/// <summary>
/// The Turnstile check page, <c>GET</c> and <c>POST /check</c> (#317; ADR-ARCH-059 decisions 4, 7 and 14):
/// anonymous, unversioned and absent from the OpenAPI document. The GET takes <c>client_id</c> and
/// <c>return_uri</c> from its query; the page's form posts them back with the widget's
/// <c>cf-turnstile-response</c>. It calls <see cref="CheckPageHandler"/> and answers what it decides.
/// </summary>
/// <remarks>
/// <para>
/// A pair configured: the page, 200 <c>text/html</c>, with the sign-in pages' content security policy, which lets
/// in Cloudflare's widget and the host's own stylesheet and icon only; once posted with a token, 303 to the return URI with the token in its fragment,
/// which a browser never sends in a request. A pair not configured: 400 with no body and no <c>Location</c>
/// (ADR-ARCH-040). A setting missing or invalid, or any failure, a store that cannot be read included: 500 with no
/// body, the response cleared first. Every answer carries <c>Cache-Control: no-store</c>, <c>Referrer-Policy: no-referrer</c> and no cookie.
/// </para>
/// <para>
/// It takes only the <see cref="HttpContext"/>, so that no antiforgery metadata is added, resolves its handler inside
/// its exception boundary, and reads no <c>Authorization</c> header and no cookie. It logs no field of the request.
/// </para>
/// </remarks>
internal static partial class CheckPageEndpoint
{
    /// <summary>The page's path.</summary>
    public const string Path = "/check";

    /// <summary>The widget's response field, Cloudflare's default (Turnstile, client-side rendering).</summary>
    public const string TokenField = "cf-turnstile-response";

    internal const string ContentSecurityPolicy =
        $"script-src {SignInPageTexts.WidgetOrigin}; frame-src {SignInPageTexts.WidgetOrigin}; frame-ancestors 'none'; base-uri 'none'; object-src 'none'"
        + HardenedEndpoint.PageAssetsPolicy;

    public static IEndpointRouteBuilder MapCheck(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(Path, [HttpMethods.Get, HttpMethods.Post], HandleAsync)
            .AllowAnonymous()
            .ExcludeFromDescription();
        return endpoints;
    }

    /// <summary>The endpoint's delegate.</summary>
    internal static async Task HandleAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CheckPageEndpoint).FullName!);
        var requestAborted = context.RequestAborted;
        try
        {
            var handler = context.RequestServices.GetRequiredService<CheckPageHandler>();
            CheckRequest request;
            if (HttpMethods.IsPost(context.Request.Method))
            {
                var form = context.Request.HasFormContentType
                    ? await context.Request.ReadFormAsync(requestAborted).ConfigureAwait(false)
                    : FormCollection.Empty;
                request = new CheckRequest(true, Single(form["client_id"]), Single(form["return_uri"]), Single(form[TokenField]));
            }
            else
            {
                var query = context.Request.Query;
                request = new CheckRequest(false, Single(query["client_id"]), Single(query["return_uri"]), null);
            }

            var response = context.Response;
            switch (await handler.HandleAsync(request, requestAborted).ConfigureAwait(false))
            {
                case CheckPageAnswer.Refused:
                    response.StatusCode = StatusCodes.Status400BadRequest;
                    Protect(response);
                    return;

                case CheckPageAnswer.Return answer:
                    response.StatusCode = StatusCodes.Status303SeeOther;
                    response.Headers.Location = answer.Location;
                    Protect(response);
                    return;

                case CheckPageAnswer.Page page:
                    var html = await context.RequestServices.GetRequiredService<ICheckPageRenderer>().RenderAsync(page, Path).ConfigureAwait(false);
                    response.StatusCode = StatusCodes.Status200OK;
                    response.ContentType = "text/html; charset=utf-8";
                    response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
                    Protect(response);
                    await response.WriteAsync(html, requestAborted).ConfigureAwait(false);
                    return;

                default:
                    Fail(context);
                    return;
            }
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, EndpointFailure.ClassOf(failure));
            Fail(context);
        }
    }

    /// <summary>The headers of every answer.</summary>
    private static void Protect(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.XContentTypeOptions = "nosniff";
    }

    /// <summary>500 with no body, the response cleared first, with the headers of every answer.</summary>
    private static void Fail(HttpContext context)
    {
        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        Protect(context.Response);
    }

    /// <summary>The value of a field given once, or null when it is missing or repeated.</summary>
    private static string? Single(StringValues values) => values.Count == 1 ? values[0] : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Check page failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string @class);
}
