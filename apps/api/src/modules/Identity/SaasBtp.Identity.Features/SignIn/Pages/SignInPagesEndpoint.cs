using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.SignIn.Pages;

/// <summary>
/// The sign-in pages, <c>GET</c> and <c>POST /connect/authorize</c>, in the pass-through of OpenIddict's
/// authorization endpoint (#318; ADR-ARCH-059 decisions 4, 7 and 14): anonymous, absent from the OpenAPI
/// document, run once OpenIddict has extracted and validated the authorization request. It reads the
/// page's fields from the posted form, calls <see cref="SignInPagesHandler"/> and writes the page it
/// returns, rendered by <see cref="ISignInPageRenderer"/>, or nothing once the person is signed in,
/// OpenIddict having answered the redirect.
/// </summary>
/// <remarks>
/// <para>
/// Every page is answered 200 <c>text/html</c>, with <c>Cache-Control: no-store</c>, a content security
/// policy that lets in Cloudflare's widget and the host's own stylesheet and icon only, <c>Referrer-Policy: no-referrer</c> and no cookie; a
/// failure is answered 500 with no body (ADR-ARCH-040). It takes only the <see cref="HttpContext"/> and
/// resolves its handler inside its exception boundary, so that a host without the module's persistence
/// answers that 500 and no antiforgery metadata is added. Before writing the 500 it clears the response,
/// so that a redirect OpenIddict prepared before the failure is never sent.
/// </para>
/// <para>
/// The code request runs inside the authorization request's unit of work, which holds a pooled
/// connection, idle, while Siteverify and the provider answer; <c>POST /api/v1/sign-in/codes</c> does not.
/// </para>
/// </remarks>
internal static partial class SignInPagesEndpoint
{
    /// <summary>The authorization endpoint's path, OpenIddict's default, which the identity host gives its server.</summary>
    public const string Path = "/connect/authorize";

    internal const string ContentSecurityPolicy =
        $"script-src {SignInPageTexts.WidgetOrigin}; frame-src {SignInPageTexts.WidgetOrigin}; frame-ancestors 'none'; base-uri 'none'; object-src 'none'"
        + HardenedEndpoint.PageAssetsPolicy;

    public static IEndpointRouteBuilder MapSignInPages(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(Path, [HttpMethods.Get, HttpMethods.Post], HandleAsync)
            .AllowAnonymous()
            .ExcludeFromDescription();
        return endpoints;
    }

    /// <summary>The endpoint's delegate.</summary>
    internal static async Task HandleAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignInPagesEndpoint).FullName!);
        var requestAborted = context.RequestAborted;
        try
        {
            var handler = context.RequestServices.GetRequiredService<SignInPagesHandler>();
            var hostStopped = context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
            PostedStep? posted = null;
            if (HttpMethods.IsPost(context.Request.Method))
            {
                var form = context.Request.HasFormContentType
                    ? await context.Request.ReadFormAsync(requestAborted).ConfigureAwait(false)
                    : FormCollection.Empty;
                posted = new PostedStep(
                    Field(form, "step"), Field(form, "flow"), Field(form, "contact"), Field(form, "cf-turnstile-response"),
                    Field(form, "code"), Field(form, "ticket"), Field(form, "creation"), Field(form, "created"));
            }

            var answer = await handler.HandleAsync(posted, context.Connection.RemoteIpAddress, requestAborted, hostStopped).ConfigureAwait(false);
            switch (answer.Page)
            {
                case SignInPage.SignedIn:
                    return;

                case SignInPage.Failed:
                    Fail(context);
                    return;
            }

            var html = await context.RequestServices.GetRequiredService<ISignInPageRenderer>().RenderAsync(answer, Path).ConfigureAwait(false);
            var response = context.Response;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "text/html; charset=utf-8";
            response.Headers.CacheControl = "no-store";
            response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers.XContentTypeOptions = "nosniff";
            var retryAfter = answer.Page switch
            {
                SignInPage.Contact contact => contact.RetryAfterSeconds,
                SignInPage.SecondContact second => second.RetryAfterSeconds,
                _ => null,
            };
            if (retryAfter is { } seconds)
                response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            await response.WriteAsync(html, requestAborted).ConfigureAwait(false);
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

    /// <summary>500 with no body, the response cleared first: no status, header or <c>Location</c> prepared before is kept.</summary>
    private static void Fail(HttpContext context)
    {
        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    }

    private static string? Field(IFormCollection form, string name) =>
        form.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Sign-in page failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string @class);
}
