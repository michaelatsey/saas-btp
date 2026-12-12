using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The person who sends the current request, as the module reads them: a slice never reads a claim, only
/// this port, which the Adapters implement from the principal the host authenticated (ADR-ARCH-034
/// decision 1).
/// </summary>
internal interface ICaller
{
    /// <summary>The signed-in person, or null when the request has none.</summary>
    SignedInPerson? Current { get; }
}

/// <summary>A signed-in person: the account and the session of their access token (ADR-ARCH-057 decision 4).</summary>
/// <param name="Account">The account, the token's <c>sub</c>.</param>
/// <param name="Session">The session, the token's <c>sid</c>.</param>
internal sealed record SignedInPerson(AccountId Account, Guid Session);
