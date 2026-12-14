using System.Security.Cryptography;
using System.Text;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;

/// <summary>
/// The accepted Turnstile tokens in <c>identity.turnstile_tokens</c>, on the caller's unit-of-work
/// transaction (ADR-ARCH-055 decision 1, ADR-ARCH-057 decision 5 (b)). Only a token's SHA-256 is
/// stored (contract.md §6).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TryAcceptAsync"/> creates the row by an insert that does nothing on conflict, then locks
/// it (<c>for update</c>): two units of work with one token serialize on it, the second being answered
/// <see cref="TokenAcceptance.Repeated"/>. A locked row whose expiry has come counts for nothing, and is
/// renewed. The acceptance is timed once the row is held, after any wait on the insert or the lock. When
/// the lock finds no row after an insert that did nothing, a prune deleted the expired row
/// in between: it inserts and locks once more, and, finding none again, answers
/// <see cref="TokenAcceptance.Repeated"/> (fail closed).
/// </para>
/// <para>
/// Writes go through <c>Database.ExecuteSqlInterpolatedAsync</c> and the lock through MicroKit's
/// <see cref="IUnitOfWorkSqlQuery{TContext}"/>, which runs only in the unit of work's own transaction; the
/// copied provider's interceptor refuses any command outside a transaction. Every value is a parameter.
/// Times come from the injected clock, truncated to whole microseconds, <c>timestamptz</c>'s resolution,
/// so that what is stored is what is compared.
/// </para>
/// </remarks>
internal sealed class TurnstileTokenStore(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    TimeProvider clock) : ITurnstileTokenStore
{
    /// <summary>The tokens this store held in its scope's unit of work, with what it found.</summary>
    private readonly Dictionary<string, HeldToken> _held = new(StringComparer.Ordinal);

    /// <summary>The transaction <see cref="_held"/>'s rows are locked in: a later unit of work of the same scope finds none.</summary>
    private Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? _transaction;

    /// <summary>A token's validity, from its acceptance ("Validity period: 300 seconds").</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromSeconds(300);

    /// <summary>How many expired rows one statement of <see cref="PruneExpiredAsync"/> deletes at most.</summary>
    internal const int PruneBatchSize = 1000;

    /// <summary>The longest token Siteverify takes.</summary>
    private const int MaxTokenLength = 2048;

    /// <inheritdoc />
    public async Task<TokenAcceptance> TryAcceptAsync(string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (token.Length > MaxTokenLength)
            throw new ArgumentException("A Turnstile token is at most 2048 characters.", nameof(token));

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var now = Now();
            var expires = now + Validity;
            var inserted = await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.turnstile_tokens (token_hash, accepted_at, expires_at)
                values ({hash}, {now}, {expires})
                on conflict (token_hash) do nothing
                """,
                cancellationToken).ConfigureAwait(false);

            var locked = await sql.SqlQueryAsync<DateTimeOffset>(
                $"""
                select expires_at as "Value" from identity.turnstile_tokens
                where token_hash = {hash}
                for update
                """,
                cancellationToken).ConfigureAwait(false);

            // The row is held from here: the acceptance is timed now, not before a wait on the insert or
            // the lock, so that its 300 seconds run from when this unit of work holds the token.
            var held = Now();
            if (inserted == 0 && locked.Count == 0)
                continue;
            if (inserted == 0 && locked[0] > held)
                return TokenAcceptance.Repeated;
            // With the system clock the two readings almost always differ, so a new row is almost always
            // re-timed by this update: one more statement per acceptance, accepted for an exact 300 s.
            if (inserted == 0 || held != now)
                await AcceptAtAsync(hash, held, cancellationToken).ConfigureAwait(false);
            return TokenAcceptance.Accepted;
        }

        return TokenAcceptance.Repeated;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The insert gives a new row an acceptance at the insert's instant, as <see cref="TryAcceptAsync"/>'s
    /// does: until <see cref="AcceptHeldAsync"/> or the end of the transaction, the row is locked, and no other
    /// unit of work reads it. A row that the lock finds gone (a prune deleted it in between) is inserted and
    /// locked once more; found gone again, it is answered repeated (fail closed).
    /// </remarks>
    public async Task<bool> HoldAsync(string token, CancellationToken cancellationToken = default)
    {
        var transaction = context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A token is held only in a unit of work's transaction.");
        if (!ReferenceEquals(transaction, _transaction))
        {
            _held.Clear();
            _transaction = transaction;
        }

        var held = await LockAsync(token, cancellationToken).ConfigureAwait(false);
        _held[token] = held;
        return !held.Repeated;
    }

    private async Task<HeldToken> LockAsync(string token, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (token.Length > MaxTokenLength)
            throw new ArgumentException("A Turnstile token is at most 2048 characters.", nameof(token));

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var now = Now();
            var inserted = await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.turnstile_tokens (token_hash, accepted_at, expires_at)
                values ({hash}, {now}, {now + Validity})
                on conflict (token_hash) do nothing
                """,
                cancellationToken).ConfigureAwait(false);

            var locked = await sql.SqlQueryAsync<DateTimeOffset>(
                $"""
                select expires_at as "Value" from identity.turnstile_tokens
                where token_hash = {hash}
                for update
                """,
                cancellationToken).ConfigureAwait(false);

            var held = Now();
            if (inserted == 0 && locked.Count == 0)
                continue;
            return new HeldToken(hash, inserted == 1, inserted == 0 && locked[0] > held, held);
        }

        return new HeldToken(hash, Created: false, Repeated: true, Now());
    }

    /// <inheritdoc />
    public async Task AcceptHeldAsync(string token, CancellationToken cancellationToken = default)
    {
        var held = HeldBefore(token);
        if (held.Repeated)
            throw new InvalidOperationException("A token accepted before is not accepted again.");

        await AcceptAtAsync(held.Hash, held.HeldAt, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ForgetHeldAsync(string token, CancellationToken cancellationToken = default)
    {
        var held = HeldBefore(token);
        if (!held.Created)
            return;

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.turnstile_tokens where token_hash = {held.Hash}", cancellationToken).ConfigureAwait(false);
    }

    private HeldToken HeldBefore(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return _transaction is not null && ReferenceEquals(context.Database.CurrentTransaction, _transaction) && _held.TryGetValue(token, out var held)
            ? held
            : throw new InvalidOperationException("Only a token this store held is accepted or forgotten.");
    }

    /// <summary>A token's row held by <see cref="HoldAsync"/>.</summary>
    /// <param name="Hash">The token's SHA-256.</param>
    /// <param name="Created">Whether this unit of work's insert created the row.</param>
    /// <param name="Repeated">Whether the row held an acceptance still within its validity, or could not be held.</param>
    /// <param name="HeldAt">The instant the row was held at, from which an acceptance runs.</param>
    private sealed record HeldToken(byte[] Hash, bool Created, bool Repeated, DateTimeOffset HeldAt);

    /// <summary>Sets the held row's acceptance to <paramref name="at"/>, and its expiry 300 seconds later.</summary>
    private Task<int> AcceptAtAsync(byte[] hash, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var expires = at + Validity;
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.turnstile_tokens set accepted_at = {at}, expires_at = {expires}
            where token_hash = {hash}
            """,
            cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// It deletes one batch of at most <see cref="PruneBatchSize"/> expired rows it can lock, in ascending
    /// order of the hash (ADR-ARCH-057 decision 5, ascending within a class), skipping a row another unit
    /// of work holds (<c>for update skip locked</c>): two prunes never wait on each other nor deadlock,
    /// and a prune never waits on a code request renewing an expired row. A row skipped is left to the
    /// next run.
    /// </remarks>
    public Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = Now();
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.turnstile_tokens
            where token_hash in (
              select token_hash from identity.turnstile_tokens
              where expires_at <= {now}
              order by token_hash
              limit {PruneBatchSize}
              for update skip locked)
            """,
            cancellationToken);
    }

    /// <summary>The clock's instant at offset zero, truncated to whole microseconds.</summary>
    private DateTimeOffset Now()
    {
        var ticks = clock.GetUtcNow().UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }
}
