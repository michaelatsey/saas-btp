using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>
/// Reads the notice a posted secret names (contract.md §3.3, <c>POST /stop/notice</c>; ADR-ARCH-049 decision 3,
/// ADR-ARCH-057 decision 10; #284). Anything not written as a secret names none, and is not looked up.
/// </summary>
internal sealed class StopNotices(IRecoveryStopStore store, INoticeStopStore stops)
{
    /// <summary>The notice, read with no lock, or null.</summary>
    /// <param name="secret">The secret as received; null when missing.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    public async Task<StopNotice?> FindAsync(string? secret, CancellationToken cancellationToken) =>
        StopSecret.TryRead(secret, out var read)
            ? await store.InUnitOfWorkAsync(token => stops.FindAsync(read, token), cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>The answer to <paramref name="secret"/>: pending, took effect or nothing to stop.</summary>
    /// <param name="secret">The secret as received; null when missing.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    public async Task<StopPageAnswer> ReadAsync(string? secret, CancellationToken cancellationToken) =>
        StopPageAnswer.Of(await FindAsync(secret, cancellationToken).ConfigureAwait(false));

    /// <summary>The answer to <paramref name="secret"/>, whose recovery was found ended under its notice's lock.</summary>
    /// <param name="secret">The secret as received.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <exception cref="InvalidOperationException">The recovery still reads as pending.</exception>
    public async Task<StopPageAnswer> ReadEndedAsync(string? secret, CancellationToken cancellationToken) =>
        await ReadAsync(secret, cancellationToken).ConfigureAwait(false) is var answer and not StopPageAnswer.Pending
            ? answer
            : throw new InvalidOperationException("A recovery whose notices have ended is still pending.");
}
