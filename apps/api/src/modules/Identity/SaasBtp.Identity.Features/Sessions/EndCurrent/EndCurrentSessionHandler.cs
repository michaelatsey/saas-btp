using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Sessions.EndCurrent;

/// <summary>Signs the caller out: ends their session, and no other (ADR-ARCH-044 decision 5; #274).</summary>
internal sealed class EndCurrentSessionHandler(ICaller caller, IAccountRepository accounts, ISessionStore sessions, IRecoveryRepository recoveries)
    : EndSessionsHandler(caller, accounts, sessions, recoveries)
{
    /// <inheritdoc />
    protected override Task<bool> ConfirmSessionAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        Sessions.EndAsync(person, cancellationToken);
}
