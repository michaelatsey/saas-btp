using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Recoveries.TakeEffect;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The effects of the recoveries, self-service and assisted, whose delay has passed (contract.md §5; TSK-6, TSK-9,
/// BP002-R13; #282, #287): each run lists those due, the first due first, and takes each with
/// <see cref="TakeRecoveryEffectHandler"/>, in a scope of its own.
/// </summary>
/// <remarks>
/// A recovery that fails, a lock held past 30 s included (ADR-ARCH-054 decision 3), is logged by its identifier and left
/// pending for the next run; the others go on. The jobs of a run follow one another, so each such wait delays the rest of
/// the run by as much. Registered before the notices' retries, so that a due recovery's own notices are ended before that
/// run would send them again.
/// </remarks>
internal sealed partial class RecoveryEffects(IServiceScopeFactory scopes, ILogger<RecoveryEffects> logger) : IScheduledBatch
{
    /// <inheritdoc />
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var due = await InScopeAsync((handler, token) => handler.DueAsync(token), cancellationToken).ConfigureAwait(false);
        foreach (var recovery in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await InScopeAsync((handler, token) => handler.TakeAsync(recovery, token), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // One recovery that fails holds back no other; the next run takes it again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogEffectFailed(logger, recovery.Value, exception);
            }
        }
    }

    private async Task<TResult> InScopeAsync<TResult>(
        Func<TakeRecoveryEffectHandler, CancellationToken, Task<TResult>> step, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await step(scope.ServiceProvider.GetRequiredService<TakeRecoveryEffectHandler>(), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "The effect of the recovery {RecoveryId} failed; the next run takes it again.")]
    private static partial void LogEffectFailed(ILogger logger, Guid recoveryId, Exception exception);
}
