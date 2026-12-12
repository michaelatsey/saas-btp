using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Means.Read;

/// <summary>
/// Reads the caller's account, with the contacts it holds, under its row's lock (contract.md §3.2,
/// <c>GET /me/means</c>; #274).
/// </summary>
internal sealed class ReadMeansHandler(ICaller caller, IAccountRepository accounts, ISessionStore sessions)
    : SignedInHandler<Account>(caller, accounts, sessions)
{
    /// <inheritdoc />
    protected override async Task<Account> OperateAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("An account whose row is held has no contact.");
}
