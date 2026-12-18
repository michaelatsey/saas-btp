using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Means.Read;

/// <summary>
/// Reads the caller's account, with the contacts it holds and its stronger factor, and its pending recovery, under its row's lock
/// (contract.md §3.2, <c>GET /me/means</c>; #274, #278, #281).
/// </summary>
internal sealed class ReadMeansHandler(
    ICaller caller, IAccountRepository accounts, ISessionStore sessions, IRecoveryRepository recoveries, IFactorStore factors)
    : SignedInHandler<AccountMeans>(caller, accounts, sessions, recoveries)
{
    /// <inheritdoc />
    protected override async Task<AccountMeans> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");

        return new AccountMeans(
            account,
            await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false),
            await Recoveries.PendingAsync(person.Account, cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>The caller's means, read under their account's row.</summary>
/// <param name="Account">The account, with its contacts.</param>
/// <param name="FactorCodesRemaining">The codes of its stronger factor that remain, or null when it has none.</param>
/// <param name="Recovery">Its pending recovery, or null.</param>
internal sealed record AccountMeans(Account Account, int? FactorCodesRemaining, PendingRecovery? Recovery);
