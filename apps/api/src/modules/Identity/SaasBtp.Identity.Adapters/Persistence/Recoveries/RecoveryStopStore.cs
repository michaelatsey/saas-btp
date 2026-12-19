using MicroKit.Persistence.EntityFrameworkCore;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary><see cref="IRecoveryStopStore"/> on the scope's unit of work (#283, #284).</summary>
internal sealed class RecoveryStopStore(ITransactionalUnitOfWork unitOfWork) : IRecoveryStopStore
{
    /// <inheritdoc />
    public Task<TOutcome> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome>> operation, CancellationToken cancellationToken = default)
        where TOutcome : class?
    {
        ArgumentNullException.ThrowIfNull(operation);

        return unitOfWork.ExecuteAsync(
            static async (run, token) =>
            {
                var outcome = await run.operation(token).ConfigureAwait(false);
                // Writes what the operation changed (a code's failure, the recovery's end): ExecuteAsync commits without it.
                await run.unitOfWork.CommitAsync(token).ConfigureAwait(false);
                return outcome;
            },
            (operation, unitOfWork),
            cancellationToken);
    }
}
