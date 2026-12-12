namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// What one token request must do to the sessions it found used twice, the record of ADR-ARCH-061 decision 8:
/// the authorizations whose redeemed token or code was presented again, and whether a statement of the
/// request did not complete. <see cref="IdentityTokenStore"/> writes it, because OpenIddict 7.9.0 hides both
/// from the host: it leaves the authorization valid, and catches the failure of either statement.
/// </summary>
/// <remarks>
/// Scoped: one record for the request, read by <see cref="SignIn.TokenPresentedAgain"/> in its unit of work,
/// and by <see cref="SignIn.SessionEndingAfterFailure"/> once that unit of work did not commit.
/// </remarks>
internal sealed class SessionsToEnd
{
    private readonly HashSet<string> _authorizations = new(StringComparer.Ordinal);

    /// <summary>The identifiers of the authorizations to revoke.</summary>
    public IReadOnlyCollection<string> Authorizations => _authorizations;

    /// <summary>The failure of the first recorded statement that did not complete: the unit of work must not commit.</summary>
    public Exception? Failure { get; private set; }

    public void Record(string authorization) => _authorizations.Add(authorization);

    public void RecordFailure(Exception failure) => Failure ??= failure;
}
