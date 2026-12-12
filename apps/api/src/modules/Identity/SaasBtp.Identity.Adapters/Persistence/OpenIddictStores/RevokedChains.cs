namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// The authorizations whose tokens OpenIddict asked to revoke in this scope, one request of the identity
/// host (ADR-ARCH-061 decision 8): <see cref="IdentityTokenStore.RevokeByAuthorizationIdAsync"/> records each
/// before its statement runs, so that a statement that fails is recorded too. OpenIddict 7.9.0 calls that
/// method when a token is reused, and leaves the authorization valid.
/// </summary>
/// <remarks>Scoped, as the store that writes it and the handler that reads it.</remarks>
internal sealed class RevokedChains
{
    private readonly HashSet<string> _authorizations = new(StringComparer.Ordinal);

    /// <summary>The authorizations' identifiers.</summary>
    public IReadOnlyCollection<string> Authorizations => _authorizations;

    public void Record(string authorization) => _authorizations.Add(authorization);
}
