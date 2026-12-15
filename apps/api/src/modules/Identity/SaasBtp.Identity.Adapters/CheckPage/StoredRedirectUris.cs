using MicroKit.Persistence.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.CheckPage;

/// <summary>
/// The OAuth redirect URIs the store holds (#317; ADR-ARCH-059 decision 7), read through OpenIddict's application
/// manager at each request: every client's, a client an earlier start wrote and whose settings were since removed
/// included. The read runs in a unit of work of its own, whose explicit transaction every command of the Identity
/// context needs (MicroKit's <see cref="ITransactionalUnitOfWork"/>, ADR-ARCH-053 decision 4); it writes nothing.
/// Registered only with a database.
/// </summary>
internal sealed class StoredRedirectUris(ITransactionalUnitOfWork unitOfWork, IOpenIddictApplicationManager applications) : IStoredRedirectUris
{
    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ReadAsync(CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(static (manager, token) => ReadAllAsync(manager, token), applications, cancellationToken);

    private static async Task<IReadOnlyList<string>> ReadAllAsync(IOpenIddictApplicationManager applications, CancellationToken cancellationToken)
    {
        var redirectUris = new List<string>();
        await foreach (var application in applications.ListAsync(count: null, offset: null, cancellationToken).ConfigureAwait(false))
            redirectUris.AddRange(await applications.GetRedirectUrisAsync(application, cancellationToken).ConfigureAwait(false));

        return redirectUris;
    }
}

/// <summary>
/// No store, so no redirect URI (#317): registered only without a database, where no client is read from a store and
/// no authorization request is answered.
/// </summary>
internal sealed class NoStoredRedirectUris : IStoredRedirectUris
{
    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ReadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
}
