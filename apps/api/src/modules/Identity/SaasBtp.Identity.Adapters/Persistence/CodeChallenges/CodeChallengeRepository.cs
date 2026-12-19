using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.CodeChallenges;

/// <summary>
/// The code challenges on the module's context, in <c>identity.code_challenges</c>, class (b) of
/// ADR-ARCH-057 decision 5: each held by an insert that does nothing on conflict, then a lock, in the
/// caller's unit-of-work transaction, and written back by that unit of work's flush.
/// </summary>
/// <remarks>
/// <para>
/// What it holds belongs to one transaction, not to its scope: it keeps the transaction it holds rows in,
/// and a hold in another transaction first forgets every challenge and the order it held, so that a later
/// unit of work of the same scope takes its own locks and reads the committed row. A record still tracked
/// from an earlier transaction is detached before the row is read again, since EF Core does not refresh a
/// tracked entity from a query. A challenge whose record the unit of work stopped tracking in the same
/// transaction, by discarding its changes, is read again in its place: its row is still locked, and
/// what was counted on the instance first returned is discarded with the rest.
/// </para>
/// <para>
/// The order of the normalized values is the byte-wise order of their UTF-8 encoding, which is
/// <c>collate "C"</c>'s, not the order of their UTF-16 code units, which differs from it for a
/// character above U+FFFF against one from U+E000 to U+FFFF.
/// </para>
/// <para>
/// The write-back runs on the context's <see cref="DbContext.SavingChanges"/> event, which EF Core raises
/// before the save interceptors, MicroKit's version step included: each challenge held in the current
/// transaction is copied into its tracked record, which the save then writes with its version bumped.
/// Instants are stored at offset zero, truncated to whole microseconds, timestamptz's resolution.
/// </para>
/// <para>
/// The insert and the lock go through <c>Database.ExecuteSqlInterpolatedAsync</c> and
/// <c>FromSqlInterpolated</c>; every value is a parameter. The lock's query is materialized as written,
/// with nothing composed around its <c>for update</c>.
/// </para>
/// </remarks>
internal sealed class CodeChallengeRepository : ICodeChallengeRepository
{
    private readonly IdentityStoreDbContext _context;
    private readonly TimeProvider _clock;
    private readonly List<(CodeChallengeRecord Record, CodeChallenge Challenge)> _held = [];
    private readonly HashSet<string> _created = new(StringComparer.Ordinal);
    private IDbContextTransaction? _transaction;

    public CodeChallengeRepository(IdentityStoreDbContext context, TimeProvider clock)
    {
        _context = context;
        _clock = clock;
        _context.SavingChanges += WriteBack;
    }

    /// <inheritdoc />
    public async ValueTask<CodeChallenge> HoldAsync(Contact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var transaction = _context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A code challenge is held only in a unit of work's transaction.");
        if (!ReferenceEquals(transaction, _transaction))
        {
            _held.Clear();
            _created.Clear();
            _transaction = transaction;
        }

        var value = contact.NormalizedValue;
        for (var i = 0; i < _held.Count; i++)
        {
            var (record, challenge) = _held[i];
            if (!string.Equals(record.NormalizedValue, value, StringComparison.Ordinal))
                continue;
            if (_context.Entry(record).State != EntityState.Detached)
                return challenge;

            _held[i] = await LockAsync(contact, cancellationToken).ConfigureAwait(false);
            return _held[i].Challenge;
        }

        if (_held.Count > 0 && ChallengeOrder.Compare(value, _held[^1].Record.NormalizedValue) < 0)
        {
            throw new InvalidOperationException(
                "Code challenges are held in ascending byte-wise order of the normalized value (ADR-ARCH-057 decision 5 (b)).");
        }

        var held = await LockAsync(contact, cancellationToken).ConfigureAwait(false);
        _held.Add(held);
        return held.Challenge;
    }

    /// <summary>Creates the row of <paramref name="contact"/> if none exists, locks it and reads it.</summary>
    /// <remarks>
    /// The row the insert met may be erased before it is locked (<see cref="CodeChallengeErasure"/>). One statement then
    /// inserts the row or locks the one it meets, so that nothing can erase it before it is read, and no number of
    /// erasures leaves the contact without a challenge (ADR-ARCH-079 decision 1).
    /// </remarks>
    private async Task<(CodeChallengeRecord Record, CodeChallenge Challenge)> LockAsync(Contact contact, CancellationToken cancellationToken)
    {
        var value = contact.NormalizedValue;
        var opened = CodeChallenge.Open(contact, _clock.GetUtcNow());
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.code_challenges (id, normalized_value, replaced_codes, consecutive_failures, aggregate_version)
            values ({opened.Id.Value}, {value}, '[]'::jsonb, 0, 1)
            on conflict (normalized_value) do nothing
            """,
            cancellationToken).ConfigureAwait(false);

        foreach (var stale in _context.ChangeTracker.Entries<CodeChallengeRecord>()
                     .Where(entry => string.Equals(entry.Entity.NormalizedValue, value, StringComparison.Ordinal))
                     .ToList())
        {
            stale.State = EntityState.Detached;
        }

        var held = await LockedAsync(value, cancellationToken).ConfigureAwait(false);
        if (held is null)
        {
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.code_challenges (id, normalized_value, replaced_codes, consecutive_failures, aggregate_version)
                values ({opened.Id.Value}, {value}, '[]'::jsonb, 0, 1)
                on conflict (normalized_value) do update set normalized_value = excluded.normalized_value
                """,
                cancellationToken).ConfigureAwait(false);
            held = await LockedAsync(value, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The code challenge just locked could not be read.");
        }

        if (held.Id == opened.Id.Value)
            _created.Add(value);

        var restored = CodeChallenge.Restore(
            new CodeChallengeId(held.Id),
            contact,
            held.LiveHash is null ? null : new LiveCode(held.LiveHash, held.LiveSentAt!.Value, held.LiveUsed!.Value),
            held.ReplacedCodes.Select(code => new ReplacedCode(code.Hash, code.SentAt)),
            held.ConsecutiveFailures,
            held.LockedUntil);
        return (held, restored);
    }

    /// <summary>The row of <paramref name="value"/>, locked and tracked, or null when there is none.</summary>
    private async Task<CodeChallengeRecord?> LockedAsync(string value, CancellationToken cancellationToken)
    {
        var rows = await _context.Set<CodeChallengeRecord>()
            .FromSqlInterpolated($"select * from identity.code_challenges where normalized_value = {value} for update")
            .AsTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    /// <inheritdoc />
    public async ValueTask<bool> ForgetCreatedAsync(CodeChallenge challenge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        if (!ReferenceEquals(_context.Database.CurrentTransaction, _transaction))
            return false;

        var index = _held.FindIndex(held => ReferenceEquals(held.Challenge, challenge));
        if (index < 0)
            return false;

        var (record, _) = _held[index];
        if (!_created.Contains(record.NormalizedValue)
            || challenge.Live is not null || challenge.Replaced.Count > 0 || challenge.ConsecutiveFailures != 0 || challenge.LockedUntil is not null
            || record.LiveHash is not null || record.ConsecutiveFailures != 0 || record.LockedUntil is not null)
        {
            return false;
        }

        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.code_challenges where id = {record.Id}", cancellationToken).ConfigureAwait(false);
        _context.Entry(record).State = EntityState.Detached;
        _held.RemoveAt(index);
        _created.Remove(record.NormalizedValue);
        return true;
    }

    /// <summary>Copies each challenge held in the current transaction into its tracked record.</summary>
    private void WriteBack(object? sender, SavingChangesEventArgs e)
    {
        if (_transaction is null || !ReferenceEquals(_context.Database.CurrentTransaction, _transaction))
            return;

        foreach (var (record, challenge) in _held)
        {
            if (_context.Entry(record).State == EntityState.Detached)
                continue;

            record.LiveHash = challenge.Live?.Hash;
            record.LiveSentAt = challenge.Live is { } live ? Stored(live.SentAt) : null;
            record.LiveUsed = challenge.Live?.Used;
            record.ConsecutiveFailures = challenge.ConsecutiveFailures;
            record.LockedUntil = challenge.LockedUntil is { } until ? Stored(until) : null;

            var replaced = challenge.Replaced.Select(code => new ReplacedCodeRecord { Hash = code.Hash, SentAt = Stored(code.SentAt) }).ToList();
            if (!replaced.Select(code => (code.Hash, code.SentAt)).SequenceEqual(record.ReplacedCodes.Select(code => (code.Hash, code.SentAt))))
                record.ReplacedCodes = replaced;
        }
    }

    /// <summary><paramref name="at"/> at offset zero, truncated to whole microseconds.</summary>
    private static DateTimeOffset Stored(DateTimeOffset at)
    {
        var ticks = at.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }
}
