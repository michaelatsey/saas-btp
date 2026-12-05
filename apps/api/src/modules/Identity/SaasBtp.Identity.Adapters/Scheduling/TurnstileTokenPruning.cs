using SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// Deletes the accepted Turnstile tokens whose 300 seconds have passed (contract.md §2 and §5,
/// ADR-ARCH-055 decision 1), one batch per unit of work, as <see cref="ITurnstileTokenStore.PruneExpiredAsync"/>
/// asks of its caller.
/// </summary>
/// <remarks>
/// It asks to be run again while a full batch comes back. A shorter batch, none included, ends it for
/// the run even when expired rows remain that another unit of work holds: the store skips them
/// (<c>for update skip locked</c>) and leaves them to a later run, so running again would meet the same
/// rows. An expired row is therefore deleted by the first run that finds it unlocked; the only unit of
/// work that holds one, a code request, renews it.
/// </remarks>
internal sealed class TurnstileTokenPruning(ITurnstileTokenStore store) : IScheduledJob
{
    public async Task<bool> RunAsync(CancellationToken cancellationToken) =>
        await store.PruneExpiredAsync(cancellationToken).ConfigureAwait(false) == TurnstileTokenStore.PruneBatchSize;
}
