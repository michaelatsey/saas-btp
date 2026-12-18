using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// Whether an account has a profile, read from Access's one published function,
/// <c>access.account_has_profile</c> (ADR-ARCH-054 decisions 1 and 2): at a recovery's request, for its new
/// contact's account, and at its effect; nothing else of Identity reads it.
/// </summary>
internal interface IAccountProfileQueries
{
    /// <summary>Whether <paramref name="account"/> has a profile now (BP002-R14).</summary>
    Task<bool> ExistsAsync(AccountId account, CancellationToken cancellationToken = default);
}
