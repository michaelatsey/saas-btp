namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The Turnstile tokens the identity host has accepted, each kept as its hash for its 300 seconds of
/// validity (contract.md §2, ADR-ARCH-055 decision 1): a token is accepted once by the host itself,
/// since Cloudflare's own reuse detection is eventually consistent.
/// </summary>
/// <remarks>
/// <para>
/// Its members run on the caller's unit-of-work transaction, and are refused outside one. An endpoint
/// that issues a code calls <see cref="TryAcceptAsync"/> first in its unit of work, once
/// <see cref="ITurnstileVerifier"/> has passed the token, before any code challenge row: the accepted
/// token's row is the first lock of class (b) (ADR-ARCH-057 decision 5). On
/// <see cref="TokenAcceptance.Repeated"/> it counts and sends nothing.
/// </para>
/// <para>
/// A unit of work that rolls back takes its acceptance with it: it counted and sent nothing, so the
/// token acceptable again still gives one effective acceptance. Two units of work with one token
/// serialize on its row, and the second is answered <see cref="TokenAcceptance.Repeated"/>.
/// </para>
/// <para>
/// It takes no contact. The identity host does not register the Identity module while it generates
/// its OpenAPI document (ADR-ARCH-057 decision 9): an endpoint takes this port with
/// <c>[FromServices]</c>, or through a parameter object.
/// </para>
/// </remarks>
internal interface ITurnstileTokenStore
{
    /// <summary>
    /// Records <paramref name="token"/>'s hash, unless a row of it is still within its validity.
    /// </summary>
    /// <param name="token">A token the verifier passed: not blank, at most 2048 characters.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>
    /// <see cref="TokenAcceptance.Accepted"/> when this unit of work recorded it, or
    /// <see cref="TokenAcceptance.Repeated"/> when it was accepted before and has not expired.
    /// </returns>
    /// <exception cref="ArgumentException">The token is blank or longer than 2048 characters.</exception>
    Task<TokenAcceptance> TryAcceptAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one bounded batch of the rows whose validity has ended (contract.md §2), on the caller's
    /// unit of work. It skips a row another unit of work holds, leaving it to the next run, so that it
    /// never waits on a code request nor on another prune.
    /// </summary>
    /// <remarks>
    /// The identity host's scheduler job (contract.md §5, #266) commits each batch in a unit of work of
    /// its own, and calls this again while it returns a full batch: a row it deleted stays locked until
    /// its unit of work commits, and a code request for that hash waits that long, then records the token
    /// anew. That wait cannot deadlock, and is nearly unreachable: a row has expired only for a token older
    /// than 300 seconds, which Siteverify refuses before the store is called.
    /// </remarks>
    /// <param name="cancellationToken">The job's cancellation.</param>
    /// <returns>The number of rows deleted, at most one batch.</returns>
    Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default);
}

/// <summary>Whether a token was accepted by this unit of work.</summary>
internal enum TokenAcceptance
{
    /// <summary>The token was accepted before and is still within its validity: refused.</summary>
    Repeated = 0,

    /// <summary>This unit of work recorded the token.</summary>
    Accepted = 1,
}
