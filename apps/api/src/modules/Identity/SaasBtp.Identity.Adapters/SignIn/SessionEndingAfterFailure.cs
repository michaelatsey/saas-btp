using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

namespace SaasBtp.Identity.Adapters.SignIn;

/// <summary>
/// Ends the sessions a token request had recorded in <see cref="SessionsToEnd"/> when its unit of work did not
/// commit (ADR-ARCH-061 decision 8): a failed statement, a failed <c>COMMIT</c>, or a client that disconnected.
/// </summary>
/// <remarks>
/// <para>
/// The identity host's unit of work middleware calls it with the exception, once the transaction is rolled
/// back and its locks released. The host uses no type of the module but its entry point (ADR-ARCH-034 §2), so
/// ASP.NET Core's <see cref="IExceptionHandler"/> is the contract between them. It never answers the request:
/// it returns <c>false</c>, and the exception goes on to the server (500).
/// </para>
/// <para>
/// Each authorization is revoked in a unit of work of a DI scope of its own, with its own context and
/// transaction, so that nothing OpenIddict tracked in the failed one is saved; its row <c>for update</c> is
/// the only lock it takes (ADR-ARCH-061 decision 2). It is not bound to the request's cancellation: a client
/// that disconnects does not keep its session. Each wait is bounded by the connection's command timeout.
/// </para>
/// <para>
/// When that fails too, the session stays active until the refresh token is presented again, or the code
/// within its 5 minutes (ADR-ARCH-061 decision 7): the Error logged names the authorization and carries both
/// failures. It throws nothing, so that the request's own exception is the one that goes on.
/// </para>
/// </remarks>
internal sealed partial class SessionEndingAfterFailure(
    IServiceScopeFactory scopes,
    ILogger<SessionEndingAfterFailure> logger) : IExceptionHandler
{
    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        // The request's own record, from its scope: this handler is a singleton, as AddExceptionHandler's are.
        foreach (var authorization in httpContext.RequestServices.GetRequiredService<SessionsToEnd>().Authorizations)
        {
            try
            {
                await EndAsync(authorization).ConfigureAwait(false);
                Ended(logger, authorization, exception);
            }
#pragma warning disable CA1031 // Any failure is logged with the request's, which goes on (ADR-ARCH-061 decision 8).
            catch (Exception second)
#pragma warning restore CA1031
            {
                NotEnded(logger, authorization, new AggregateException(exception, second));
            }
        }

        return false;
    }

    private async Task EndAsync(string authorization)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                static async (state, cancellationToken) =>
                {
                    // The store IdentityModule registers in place of OpenIddict's: revoking by identifier is its own.
                    var authorizations = (IdentityAuthorizationStore)state.ServiceProvider
                        .GetRequiredService<IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>>>();
                    await authorizations.RevokeValidByIdsAsync([state.authorization], cancellationToken).ConfigureAwait(false);
                },
                (scope.ServiceProvider, authorization),
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error,
        Message = "A token request that presented a redeemed token or code again failed. The session of authorization {Authorization} was ended in a unit of work of its own.")]
    private static partial void Ended(ILogger logger, string authorization, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error,
        Message = "A token request that presented a redeemed token or code again failed, and so did the unit of work of its own that ends the session of authorization {Authorization}: the session may still be active.")]
    private static partial void NotEnded(ILogger logger, string authorization, Exception exception);
}
