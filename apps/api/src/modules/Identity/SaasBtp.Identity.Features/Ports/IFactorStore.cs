using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The accounts' stronger factors (contract.md §2, "Stronger factor"; ADR-ARCH-048 decision 1): a set of ten
/// one-time codes of 12 digits, held through ASP.NET Core Identity's recovery-code API, which the Adapters
/// implement (ADR-ARCH-034 decision 1), each stored only as a salted hash.
/// </summary>
/// <remarks>
/// A factor's rows belong to its account, class (e) of ADR-ARCH-057 decision 5: the caller holds the account's
/// row in the unit of work's transaction, <c>for update</c> to register, and the unit of work's commit writes
/// what <see cref="RegisterAsync"/> adds.
/// </remarks>
internal interface IFactorStore
{
    /// <summary>How many codes of <paramref name="account"/>'s factor remain, or null when it has none.</summary>
    /// <param name="account">The account, whose row the caller holds.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The codes no proof has used, or null.</returns>
    Task<int?> RemainingAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// Registers a factor for <paramref name="account"/>, which has none, in the caller's unit of work, and
    /// stamps the account's modification with <paramref name="at"/> and <paramref name="by"/>.
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>.</param>
    /// <param name="at">The registration's instant.</param>
    /// <param name="by">The signed-in person.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The ten codes, to be shown once and never written anywhere else (contract.md §6).</returns>
    /// <exception cref="InvalidOperationException">The account already has a factor, or is not stored; nothing is written.</exception>
    Task<IReadOnlyList<string>> RegisterAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken);
}
