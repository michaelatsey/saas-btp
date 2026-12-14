namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The Turnstile tokens the identity host has accepted, each kept as its hash for its 300 seconds of
/// validity (contract.md §2, ADR-ARCH-055 decision 1): a token is accepted once by the host itself,
/// since Cloudflare's own reuse detection is eventually consistent.
/// </summary>
/// <remarks>
/// <para>
/// Its members run on the caller's unit-of-work transaction, and are refused outside one. The sign-in
/// code request (#395) calls <see cref="TryAcceptAsync"/> once <see cref="ITurnstileVerifier"/> has
/// passed the token, in a unit of work of its own that holds only the token's row (class (b) of
/// ADR-ARCH-057 decision 5) and commits before the per-IP permit is taken and before any code challenge
/// row: a token that took a permit can never be accepted again, whatever happens after (F6 of #270). On
/// <see cref="TokenAcceptance.Repeated"/> the request counts and sends nothing.
/// </para>
/// <para>
/// Two units of work with one token serialize on its row, and the second is answered
/// <see cref="TokenAcceptance.Repeated"/>. A unit of work that rolls back before its commit takes its
/// acceptance with it: it took no permit, counted and sent nothing.
/// </para>
/// <para>
/// It takes no contact. The identity host does not register the Identity module while it generates
/// its OpenAPI document (ADR-ARCH-057 decision 9): an endpoint resolves this port inside its exception
/// boundary, from the request's services, so that the document does not read it as the body and a host
/// without it answers the endpoint's own 500.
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
    /// Holds <paramref name="token"/>'s row for the signed-in code request's recording (#276), class (b):
    /// created by an insert that does nothing on conflict, then locked, and not accepted yet. The recording
    /// decides under its locks whether the token is read at all: <see cref="AcceptHeldAsync"/> accepts it, and
    /// <see cref="ForgetHeldAsync"/> deletes the row this unit of work created for a token it does not read.
    /// The acceptance is rolled back with the recording, unlike <see cref="TryAcceptAsync"/>'s (F6 of #270):
    /// a recording that rolls back after its permit has sent nothing, so the token can only buy one more
    /// permit, which the per-IP limit still counts.
    /// </summary>
    /// <param name="token">A token the verifier passed: not blank, at most 2048 characters.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>
    /// Whether the token may be accepted: false when its row held an acceptance still within its validity
    /// (repeated), or could not be held (fail closed).
    /// </returns>
    /// <exception cref="ArgumentException">The token is blank or longer than 2048 characters.</exception>
    /// <remarks>
    /// The store keeps what it held for the rest of its scope, so that the two calls below take the token
    /// itself, as every member of this port does, and never a contact.
    /// </remarks>
    Task<bool> HoldAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>Accepts the token <see cref="HoldAsync"/> held in this unit of work and found not accepted before.</summary>
    /// <param name="token">The token held.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>A task completed once written.</returns>
    /// <exception cref="InvalidOperationException">This store did not hold the token, or found it repeated.</exception>
    Task AcceptHeldAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>Deletes the row <see cref="HoldAsync"/> created in this unit of work; leaves any other row as it was.</summary>
    /// <param name="token">The token held.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>A task completed once written.</returns>
    /// <exception cref="InvalidOperationException">This store did not hold the token.</exception>
    Task ForgetHeldAsync(string token, CancellationToken cancellationToken = default);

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
