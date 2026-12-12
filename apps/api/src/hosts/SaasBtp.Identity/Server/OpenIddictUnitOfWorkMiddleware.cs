using Microsoft.AspNetCore.Diagnostics;

namespace SaasBtp.Identity.Server;

/// <summary>
/// Runs every request to the authorization and token endpoints in one unit of work (MicroKit's
/// <see cref="ITransactionalUnitOfWork"/>), so that OpenIddict's store, which reads and writes through
/// the Identity context, runs in the unit of work's explicit transaction, as every command of that
/// context must (ADR-ARCH-053 decision 4; the maintainer's decision on F5 in #271).
/// </summary>
/// <remarks>
/// <para>
/// It is placed before <c>UseAuthentication</c>: OpenIddict's ASP.NET Core host,
/// <c>OpenIddictServerAspNetCoreHandler</c>, is an <c>IAuthenticationRequestHandler</c>
/// (OpenIddict 7.9.0, <c>src/OpenIddict.Server.AspNetCore/OpenIddictServerAspNetCoreHandler.cs</c>),
/// and ASP.NET Core's <c>AuthenticationMiddleware.Invoke</c> calls <c>HandleRequestAsync</c> on every
/// such scheme before anything else, so OpenIddict handles its endpoints inside the authentication
/// middleware.
/// </para>
/// <para>
/// OpenIddict writes its answer inside that call, through <c>HttpResponse.Body</c>, and never starts
/// the response itself (<c>OpenIddictServerAspNetCoreHandlers.cs</c>). The body is therefore written to
/// a buffer, the transaction committed, and only then the buffer copied to the client: a response
/// never reports rows that were not committed. On an exception the transaction is rolled back,
/// nothing is sent, and the exception goes on (500). The context's failures are not retried
/// (<c>IdentityModule</c>), so the request runs once.
/// </para>
/// <para>
/// A unit of work that does not commit, whatever the cause, a client that disconnects included, is given to
/// the registered <see cref="IExceptionHandler"/>s once it is rolled back, before the exception goes on: the
/// Identity module then ends the session of a redeemed token or code presented again, in a unit of work of
/// its own (ADR-ARCH-061 decision 8). They are called here, with a token nothing cancels, rather than by
/// ASP.NET Core's exception handler middleware, which skips them when the client has disconnected.
/// </para>
/// <para>
/// Every other path, discovery and the JWKS included, runs outside any transaction. Without a
/// connection string no unit of work is registered and the request is not wrapped.
/// </para>
/// </remarks>
internal sealed class OpenIddictUnitOfWorkMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var unitOfWork = IsTransactional(context.Request.Path)
            ? context.RequestServices.GetService<ITransactionalUnitOfWork>()
            : null;
        if (unitOfWork is null)
        {
            await next(context);
            return;
        }

        var client = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await unitOfWork.ExecuteAsync(
                static (request, _) => request.next(request.context),
                (next, context),
                context.RequestAborted);
        }
        catch (Exception exception)
        {
            foreach (var handler in context.RequestServices.GetServices<IExceptionHandler>())
                await handler.TryHandleAsync(context, exception, CancellationToken.None);

            throw;
        }
        finally
        {
            context.Response.Body = client;
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(client, context.RequestAborted);
    }

    /// <summary>
    /// The two endpoints, matched as OpenIddict matches its endpoints: without regard to case, and with
    /// or without one trailing slash (OpenIddict 7.9.0, <c>src/OpenIddict.Server/OpenIddictServerHandlers.cs</c>,
    /// <c>InferEndpointType</c>).
    /// </summary>
    private static bool IsTransactional(PathString path)
    {
        var value = path.Value is { Length: > 1 } text && text[^1] == '/' ? text[..^1] : path.Value;

        return string.Equals(value, OpenIddictServer.AuthorizationPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, OpenIddictServer.TokenPath, StringComparison.OrdinalIgnoreCase);
    }
}
