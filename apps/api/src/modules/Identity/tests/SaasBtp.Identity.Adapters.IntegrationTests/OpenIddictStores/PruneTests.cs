using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Adapters.Scheduling;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;

/// <summary>
/// The prune's batches, its bound, its end at the first failed statement, and its re-check of an
/// authorization's tokens (ADR-ARCH-061 decisions 4 and 6, #356 Done when 6 to 9); the failures on a
/// table lock are in <see cref="PruneTableLockTests"/>. Each test first prunes every old entry nothing
/// holds, so that it reads its own rows only.
/// </summary>
[Collection(OldEntries.Name)]
public sealed class PruneTests(IdentityDatabase database)
{
    private const string Job = nameof(OpenIddictPruning);

    /// <summary>
    /// A phase ends at its first batch that locks no row because every matching row is held by another
    /// transaction: one locking statement a phase, no <c>delete</c>, the run succeeds; once the holder ends,
    /// the next run deletes those rows.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_APrunePhaseStopsAtABatchThatLocksNoRow()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        Guid[] tokens =
        [
            await Rows.TokenAsync(database, subject, "revoked", old, null, now + TimeSpan.FromDays(10)),
            await Rows.TokenAsync(database, subject, "revoked", old, null, now + TimeSpan.FromDays(10)),
        ];
        Guid[] authorizations =
        [
            await Rows.AuthorizationAsync(database, subject, "revoked", old),
            await Rows.AuthorizationAsync(database, subject, "revoked", old),
        ];
        var gate = new StatementGate();
        await using var module = Module(database.Identity, new FakeTimeProvider(now), configure: gate.AddTo);

        await using (var holder = await Held.BeginAsync(database.Identity))
        {
            Assert.Equal(2, (await holder.IdsAsync("select id from identity.tokens where id = any(@ids) for update", ("ids", tokens))).Count);
            Assert.Equal(2, (await holder.IdsAsync("select id from identity.authorizations where id = any(@ids) for update", ("ids", authorizations))).Count);

            await Prune.RunAsync(module);

            Assert.Single(gate.Containing(Markers.PruneTokens));
            Assert.Single(gate.Containing(Markers.PruneAuthorizations));
            Assert.DoesNotContain(gate.Statements, statement => Markers.DeletesTokens(statement.Text) || Markers.DeletesAuthorizations(statement.Text));
            foreach (var token in tokens)
                Assert.NotNull(await Rows.TokenStatusAsync(database, token));
            foreach (var authorization in authorizations)
                Assert.NotNull(await Rows.AuthorizationStatusAsync(database, authorization));
        }

        await Prune.RunAsync(module);
        foreach (var token in tokens)
            Assert.Null(await Rows.TokenStatusAsync(database, token));
        foreach (var authorization in authorizations)
            Assert.Null(await Rows.AuthorizationStatusAsync(database, authorization));
    }

    /// <summary>
    /// A batch locks and deletes at most 1,000 rows, under the module's own registration (ADR-ARCH-061
    /// decision 4): of 1,001 old tokens and 1,001 old authorizations with no token, each phase's first
    /// <c>delete</c> takes the first 1,000 in identifier order, its second the last one, and its third
    /// locking statement locks no row and ends the phase.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_APruneBatchTakesAtMost1000Rows()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = (now - Rows.Old).UtcDateTime;
        var tokens = Enumerable.Range(0, 1_001).Select(_ => Guid.CreateVersion7()).ToArray();
        var authorizations = Enumerable.Range(0, 1_001).Select(_ => Guid.CreateVersion7()).ToArray();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.tokens (id, creation_date, expiration_date, status, subject, type)
            select id, @old, @expires, 'revoked', 'batch', @type from unnest(@tokens) as u(id);
            insert into identity.authorizations (id, creation_date, status, subject, type)
            select id, @old, 'revoked', 'batch', 'ad-hoc' from unnest(@authorizations) as u(id);
            """,
            ("old", old), ("expires", (now + TimeSpan.FromDays(10)).UtcDateTime), ("tokens", tokens), ("authorizations", authorizations),
            ("type", TokenTypeIdentifiers.RefreshToken));
        var gate = new StatementGate();
        await using var module = Module(database.Identity, new FakeTimeProvider(now), configure: gate.AddTo);

        await Prune.RunAsync(module);

        Assert.Equal(3, gate.Containing(Markers.PruneTokens).Count);
        Assert.Equal(3, gate.Containing(Markers.PruneAuthorizations).Count);
        AssertBatches(gate.Statements.Where(statement => Markers.DeletesTokens(statement.Text)), tokens);
        AssertBatches(gate.Statements.Where(statement => Markers.DeletesAuthorizations(statement.Text)), authorizations);
        Assert.Equal(0, await CountAsync("tokens", tokens));
        Assert.Equal(0, await CountAsync("authorizations", authorizations));

        static void AssertBatches(IEnumerable<Statement> deletes, Guid[] seeded)
        {
            var ordered = seeded.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
            var batches = deletes.Select(Statements.LockedIdentifiers).ToList();
            Assert.Equal(2, batches.Count);
            Assert.Equal(ordered[..1_000], batches[0]);
            Assert.Equal(ordered[1_000..], batches[1]);
        }
    }

    /// <summary>
    /// A phase stops after 1,000 batches. The batch is set to 1 row, the cap kept at 1,000: of 1,001 old
    /// tokens and 1,001 old authorizations with no token, one run deletes 1,000 of each, in 1,000 locking
    /// statements a phase, and leaves one of each to the next run. (1,000 batches of 1,000 rows would need
    /// 1,000,001 rows, each batch reading again in one transaction the rows the earlier ones deleted.)
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_APrunePhaseStopsAfter1000Batches()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = (now - Rows.Old).UtcDateTime;
        var tokens = Enumerable.Range(0, 1_001).Select(_ => Guid.CreateVersion7()).ToArray();
        var authorizations = Enumerable.Range(0, 1_001).Select(_ => Guid.CreateVersion7()).ToArray();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.tokens (id, creation_date, expiration_date, status, subject, type)
            select id, @old, @expires, 'revoked', 'cap', @type from unnest(@tokens) as u(id);
            insert into identity.authorizations (id, creation_date, status, subject, type)
            select id, @old, 'revoked', 'cap', 'ad-hoc' from unnest(@authorizations) as u(id);
            """,
            ("old", old), ("expires", (now + TimeSpan.FromDays(10)).UtcDateTime), ("tokens", tokens), ("authorizations", authorizations),
            ("type", TokenTypeIdentifiers.RefreshToken));
        var gate = new StatementGate();
        await using var module = Module(database.Identity, new FakeTimeProvider(now), configure: services =>
        {
            services.Replace(ServiceDescriptor.Singleton(new OpenIddictPruneBatch(1, 1_000)));
            gate.AddTo(services);
        });

        await Prune.RunAsync(module);

        Assert.Equal(1_000, gate.Containing(Markers.PruneTokens).Count);
        Assert.Equal(1_000, gate.Containing(Markers.PruneAuthorizations).Count);
        Assert.Equal(1, await CountAsync("tokens", tokens));
        Assert.Equal(1, await CountAsync("authorizations", authorizations));

        await Prune.RunAsync(module);

        Assert.Equal(1_002, gate.Containing(Markers.PruneTokens).Count);
        Assert.Equal(1_002, gate.Containing(Markers.PruneAuthorizations).Count);
        Assert.Equal(0, await CountAsync("tokens", tokens));
        Assert.Equal(0, await CountAsync("authorizations", authorizations));
    }

    /// <summary>
    /// A token committed to an authorization after the authorization batch's locking statement took its
    /// snapshot and before it locked that row (ADR-ARCH-061 decision 4). The statement is made to wait, while
    /// it reads authorization A, on an advisory lock the test holds; meanwhile a token of A is inserted and
    /// committed; then the lock is released. A is locked and returned, then kept by the <c>delete</c>'s
    /// re-check; the rest of the batch is deleted; no 23503 is raised. While the prune still holds A, before
    /// its commit, a token inserted for A waits, and is written once the prune ends.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_ATokenCommittedInTheSnapshotWindowKeepsItsAuthorization()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        var kept = await Rows.AuthorizationAsync(database, subject, "revoked", old);
        var pruned = await Rows.AuthorizationAsync(database, subject, "revoked", old);
        var key = Random.Shared.NextInt64();
        var gate = new StatementGate();
        gate.RewriteOnce(
            text => text.Contains(Markers.PruneAuthorizations, StringComparison.Ordinal),
            text => ReplaceOnce(text, "order by a.id", $"and (a.id <> '{kept}'::uuid or pg_advisory_xact_lock_shared({key})::text = '')\norder by a.id"));
        var beforeCommit = gate.PauseBefore(Markers.PruneAuthorizations, occurrence: 2);
        var pruneConnection = Rows.Named(database, "prune-window");
        await using var module = Module(pruneConnection, new FakeTimeProvider(now), configure: gate.AddTo);

        await using var advisory = await Held.BeginAsync(database.Identity);
        await advisory.ExecuteAsync("select pg_advisory_xact_lock(@key)", ("key", key));
        var pruning = Prune.RunAsync(module);
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(pruneConnection), "advisory");

        var inWindow = await Rows.TokenAsync(database, subject, "valid", now, kept, now + TimeSpan.FromDays(10));
        await advisory.DisposeAsync();
        await beforeCommit.Reached;

        var insertConnection = Rows.Named(database, "insert-held");
        await using var inserter = await Held.BeginAsync(insertConnection);
        var later = Guid.CreateVersion7();
        var inserting = inserter.ExecuteAsync(
            """
            insert into identity.tokens (id, authorization_id, creation_date, expiration_date, status, subject, type)
            values (@id, @authorization, now(), now() + interval '10 days', 'valid', @subject, @type)
            """,
            ("id", later), ("authorization", kept), ("subject", subject), ("type", TokenTypeIdentifiers.RefreshToken));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(insertConnection));
        beforeCommit.Release();

        await pruning.WaitAsync(Patience, cancellationToken);
        Assert.Equal(1, await inserting.WaitAsync(Patience, cancellationToken));
        await inserter.CommitAsync();

        Assert.Empty(gate.Failed);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, kept));
        Assert.Null(await Rows.AuthorizationStatusAsync(database, pruned));
        Assert.Equal("valid", await Rows.TokenStatusAsync(database, inWindow));
        Assert.Equal("valid", await Rows.TokenStatusAsync(database, later));
    }

    /// <summary>
    /// An authorization batch that locks rows but deletes none does not end the phase: only a batch that
    /// locks no row does (ADR-ARCH-061 decision 4). Batches of one row: the first locks authorization A, which
    /// gained a token after the statement's snapshot (held while it reads A, as in
    /// <see cref="ADR_ARCH_061_ATokenCommittedInTheSnapshotWindowKeepsItsAuthorization"/>), and its
    /// <c>delete</c>'s re-check keeps A; the second, in the same run, locks and deletes B, the next eligible
    /// authorization; the third locks no row and ends the phase.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_AnAuthorizationBatchThatDeletesNoRowDoesNotEndThePhase()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        Guid[] pair =
        [
            await Rows.AuthorizationAsync(database, subject, "revoked", old),
            await Rows.AuthorizationAsync(database, subject, "revoked", old),
        ];
        var ordered = pair.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        var (kept, next) = (ordered[0], ordered[1]);
        var key = Random.Shared.NextInt64();
        var gate = new StatementGate();
        gate.RewriteOnce(
            text => text.Contains(Markers.PruneAuthorizations, StringComparison.Ordinal),
            text => ReplaceOnce(text, "order by a.id", $"and (a.id <> '{kept}'::uuid or pg_advisory_xact_lock_shared({key})::text = '')\norder by a.id"));
        var pruneConnection = Rows.Named(database, "prune-kept-batch");
        await using var module = Module(pruneConnection, new FakeTimeProvider(now), configure: services =>
        {
            services.Replace(ServiceDescriptor.Singleton(new OpenIddictPruneBatch(1, 1_000)));
            gate.AddTo(services);
        });

        await using var advisory = await Held.BeginAsync(database.Identity);
        await advisory.ExecuteAsync("select pg_advisory_xact_lock(@key)", ("key", key));
        var pruning = Prune.RunAsync(module);
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(pruneConnection), "advisory");
        var token = await Rows.TokenAsync(database, subject, "valid", now, kept, now + TimeSpan.FromDays(10));
        await advisory.DisposeAsync();
        await pruning.WaitAsync(Patience, cancellationToken);

        var deletes = gate.Statements.Where(statement => Markers.DeletesAuthorizations(statement.Text)).Select(Statements.LockedIdentifiers).ToList();
        Assert.Equal(2, deletes.Count);
        Assert.Equal([kept], deletes[0]);
        Assert.Equal([next], deletes[1]);
        Assert.Equal(3, gate.Containing(Markers.PruneAuthorizations).Count);
        Assert.Empty(gate.Failed);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, kept));
        Assert.Null(await Rows.AuthorizationStatusAsync(database, next));
        Assert.Equal("valid", await Rows.TokenStatusAsync(database, token));
    }

    /// <summary>
    /// The lock decision 4 relies on: an authorization the prune holds, locked by its batch and not yet
    /// deleted, makes a token inserted for it wait on the prune's transaction (the foreign key's check); the
    /// prune then deletes it, its re-check not seeing the uncommitted token, and commits; the insert fails
    /// with 23503 on <c>fk_tokens__authorizations</c>.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_ATokenInsertedForAnAuthorizationThePruneHoldsWaitsForThePrune()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var subject = Guid.NewGuid().ToString();
        var held = await Rows.AuthorizationAsync(database, subject, "revoked", now - Rows.Old);
        var gate = new StatementGate();
        var beforeDelete = gate.PauseBefore(Markers.DeletesAuthorizations);
        var pruneConnection = Rows.Named(database, "prune-fk");
        await using var module = Module(pruneConnection, new FakeTimeProvider(now), configure: gate.AddTo);

        var pruning = Prune.RunAsync(module);
        await beforeDelete.Reached;

        var insertConnection = Rows.Named(database, "insert-fk");
        await using var inserter = await Held.BeginAsync(insertConnection);
        var inserting = inserter.ExecuteAsync(
            """
            insert into identity.tokens (id, authorization_id, creation_date, expiration_date, status, subject, type)
            values (@id, @authorization, now(), now() + interval '10 days', 'valid', @subject, @type)
            """,
            ("id", Guid.CreateVersion7()), ("authorization", held), ("subject", subject), ("type", TokenTypeIdentifiers.RefreshToken));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(insertConnection));
        Assert.Single(await database.ReadAsSuperuserAsync(
            """
            select blocker.pid::text from pg_stat_activity waiter
            join pg_stat_activity blocker on blocker.pid = any(pg_blocking_pids(waiter.pid))
            where waiter.application_name = @waiter and blocker.application_name = @blocker
            """,
            ("waiter", Rows.ApplicationName(insertConnection)), ("blocker", Rows.ApplicationName(pruneConnection))));

        beforeDelete.Release();
        await pruning.WaitAsync(Patience, cancellationToken);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => inserting.WaitAsync(Patience, cancellationToken));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refused.SqlState);
        Assert.Equal("fk_tokens__authorizations", refused.ConstraintName);
        Assert.Null(await Rows.AuthorizationStatusAsync(database, held));
    }

    /// <summary>
    /// ADR-ARCH-061 decision 6: the prune made to fail with a deadlock (40P01) is rolled back, logged, and
    /// the next run prunes. Under the job's settings the prune can be the deadlock's victim only at a 1 ms
    /// <c>deadlock_timeout</c>, where its lock timeout equals it (PostgreSQL aborts the process that runs the
    /// check), which no test can order: the failure is injected, its authorization locking statement
    /// replaced once by one that raises SQLSTATE 40P01.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_APruneMadeToFailWithADeadlockRollsBackAndTheNextRunPrunes()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        var token = await Rows.TokenAsync(database, subject, "revoked", old, null, now + TimeSpan.FromDays(10));
        var authorization = await Rows.AuthorizationAsync(database, subject, "revoked", old);
        var (module, gate, transactions, logs) = Observed(database, now);
        gate.RewriteOnce(
            text => text.Contains(Markers.PruneAuthorizations, StringComparison.Ordinal),
            _ => "do $$ begin raise exception 'injected deadlock' using errcode = '40P01'; end $$");
        await using (module)
        {
            await SchedulerOf(module).RunOnceAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken);

            AssertEndedAt(gate, "injected deadlock");
            Assert.Equal("revoked", await Rows.TokenStatusAsync(database, token));
            Assert.Equal(1, transactions.RolledBack);
            AssertOneError(logs, PostgresErrorCodes.DeadlockDetected);

            await Prune.RunAsync(module);
            Assert.Null(await Rows.TokenStatusAsync(database, token));
            Assert.Null(await Rows.AuthorizationStatusAsync(database, authorization));
        }
    }

    /// <summary>The module running the OpenIddict prune alone, its statements, transactions and logs observed.</summary>
    internal static (ModuleServices Module, StatementGate Gate, RollbackCounter Transactions, CapturingLoggerProvider Logs) Observed(IdentityDatabase database, DateTimeOffset now)
    {
        var gate = new StatementGate();
        var transactions = new RollbackCounter();
        var logs = new CapturingLoggerProvider();
        var module = Module(database.Identity, new FakeTimeProvider(now), logs, Prune.OnlyOpenIddictPruning(services =>
        {
            gate.AddTo(services);
            transactions.AddTo(services);
        }));
        return (module, gate, transactions, logs);
    }

    /// <summary>
    /// One statement failed, the one holding <paramref name="marker"/>, and it was the last its transaction
    /// sent: the prune ended at its first failed statement.
    /// </summary>
    internal static Statement AssertEndedAt(StatementGate gate, string marker)
    {
        var failed = Assert.Single(gate.Failed);
        Assert.Contains(marker, failed.Text, StringComparison.Ordinal);
        var ofItsTransaction = gate.Statements.Where(statement => statement.Transaction == failed.Transaction).ToList();
        Assert.Equal(failed.Text, ofItsTransaction[^1].Text);
        Assert.Single(ofItsTransaction, statement => statement.Text == failed.Text);
        return failed;
    }

    /// <summary>
    /// The scheduler logged one entry at Warning or above, an Error for the prune holding
    /// <paramref name="sqlState"/>; the job logged none. (EF Core also logs the failed command, in its own
    /// categories.)
    /// </summary>
    internal static void AssertOneError(CapturingLoggerProvider logs, string sqlState)
    {
        Assert.DoesNotContain(logs.Entries, entry => entry.Category == typeof(OpenIddictPruning).FullName && entry.Level >= LogLevel.Warning);
        var error = Assert.Single(logs.Entries, entry => entry.Category == typeof(Scheduler).FullName && entry.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Contains(Job, error.Message, StringComparison.Ordinal);
        Assert.Contains(sqlState, error.Exception, StringComparison.Ordinal);
    }

    private async Task<int> CountAsync(string table, Guid[] ids) =>
        (await database.ReadAsSuperuserAsync($"select id::text from identity.{table} where id = any(@ids)", ("ids", ids))).Count;

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        var at = text.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.True(at >= 0, text);
        return string.Concat(text.AsSpan(0, at), newValue, text.AsSpan(at + oldValue.Length));
    }
}

/// <summary>
/// The prune made to fail on a table lock, in either phase (ADR-ARCH-061 decision 4, #356 Done when 7). The
/// superuser locks a whole table in exclusive mode, so these tests run alone (<see cref="WholeTables"/>).
/// </summary>
[Collection(WholeTables.Name)]
public sealed class PruneTableLockTests(IdentityDatabase database)
{
    /// <summary>
    /// A prune made to fail on a lock timeout in the token phase (the token table held in exclusive mode
    /// by the superuser) sends no further statement, never calls the authorization prune, rolls back and
    /// logs one error; the next run prunes.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_ALockTimeoutInTheTokenPhaseEndsThePrune()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        var token = await Rows.TokenAsync(database, subject, "revoked", old, null, now + TimeSpan.FromDays(10));
        var authorization = await Rows.AuthorizationAsync(database, subject, "revoked", old);
        var (module, gate, transactions, logs) = PruneTests.Observed(database, now);
        await using (module)
        {
            await using (var holder = await Held.BeginAsync(database.Superuser))
            {
                await holder.ExecuteAsync("lock table identity.tokens in exclusive mode");
                await SchedulerOf(module).RunOnceAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken);
            }

            var failed = PruneTests.AssertEndedAt(gate, Markers.PruneTokens);
            Assert.Empty(gate.Containing(Markers.PruneAuthorizations));
            Assert.Equal(1, transactions.RolledBack);
            PruneTests.AssertOneError(logs, PostgresErrorCodes.LockNotAvailable);
            Assert.Contains(Markers.PruneTokens, failed.Text, StringComparison.Ordinal);

            await Prune.RunAsync(module);
            Assert.Null(await Rows.TokenStatusAsync(database, token));
            Assert.Null(await Rows.AuthorizationStatusAsync(database, authorization));
        }
    }

    /// <summary>
    /// A prune made to fail in the authorization phase (the authorization table held in exclusive mode;
    /// the token phase only reads it) sends no further statement and rolls back, the token phase's
    /// deletions included, and logs one error; the next run prunes.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_AFailureInTheAuthorizationPhaseRollsBackTheTokenPhase()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        var token = await Rows.TokenAsync(database, subject, "revoked", old, null, now + TimeSpan.FromDays(10));
        var authorization = await Rows.AuthorizationAsync(database, subject, "revoked", old);
        var (module, gate, transactions, logs) = PruneTests.Observed(database, now);
        await using (module)
        {
            await using (var holder = await Held.BeginAsync(database.Superuser))
            {
                await holder.ExecuteAsync("lock table identity.authorizations in exclusive mode");
                await SchedulerOf(module).RunOnceAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken);
            }

            var failed = PruneTests.AssertEndedAt(gate, Markers.PruneAuthorizations);
            Assert.Contains(gate.Statements, statement => statement.Transaction == failed.Transaction && Markers.DeletesTokens(statement.Text));
            Assert.Equal("revoked", await Rows.TokenStatusAsync(database, token));
            Assert.Equal(1, transactions.RolledBack);
            PruneTests.AssertOneError(logs, PostgresErrorCodes.LockNotAvailable);

            await Prune.RunAsync(module);
            Assert.Null(await Rows.TokenStatusAsync(database, token));
            Assert.Null(await Rows.AuthorizationStatusAsync(database, authorization));
        }
    }
}
