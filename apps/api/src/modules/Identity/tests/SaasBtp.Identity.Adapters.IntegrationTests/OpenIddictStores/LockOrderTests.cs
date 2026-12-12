using Microsoft.Extensions.Time.Testing;
using Npgsql;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;

/// <summary>
/// A revocation locks its rows in ascending identifier, on the changed table only (ADR-ARCH-061 decision 3,
/// #356 Done when 2). Another transaction holds one row the revocation selects, first, in the middle or last
/// in identifier order; the revocation waits on it. Then: every row below it is locked by the revocation and
/// none above (<c>for share skip locked</c> returns exactly the rows above the held one); the lock's
/// strength, read with <c>for key share skip locked</c> over the rows below, which conflicts only with
/// <c>for update</c> (PostgreSQL 17, 13.3.2, Table 13.3): a token revocation locks <c>for no key update</c>,
/// so the probe takes every one of them, and an authorization revocation <c>for update</c>, so it takes none;
/// and the other table's rows are all free (<c>for update skip locked</c> takes every one).
/// </summary>
/// <remarks>
/// It may run in parallel with the prune: its rows are created now, valid and unexpired, of valid
/// authorizations, which the prune never selects.
/// </remarks>
public sealed class RevocationLockOrderTests(IdentityDatabase database)
{
    public enum Revocation
    {
        TokensByAuthorization,
        TokensBySubject,
        TokensByAuthorizations,
        AuthorizationsBySubject,
        AuthorizationsByIdentifiers,
        ValidAuthorizationsByIdentifiers,
        AuthorizationsFromASession,
    }

    public enum Position
    {
        First,
        Middle,
        Last,
    }

    public static TheoryData<Revocation, Position> Cases()
    {
        var cases = new TheoryData<Revocation, Position>();
        foreach (var revocation in Enum.GetValues<Revocation>())
            foreach (var position in Enum.GetValues<Position>())
                cases.Add(revocation, position);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ADR_ARCH_061_ARevocationLocksItsRowsInAscendingIdentifierOnTheChangedTableOnly(Revocation revocation, Position position)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var now = NowToTheMicrosecond();
        var subject = Guid.NewGuid().ToString();
        var sessions = new List<Guid>();
        for (var index = 0; index < 4; index++)
            sessions.Add(await Rows.AuthorizationAsync(database, subject, "valid", now));

        // The sessions' tokens, created in turn, so that their identifiers interleave.
        var tokens = new List<(Guid Id, Guid Session)>();
        for (var index = 0; index < 12; index++)
        {
            var session = sessions[index % 2];
            tokens.Add((await Rows.TokenAsync(database, subject, "valid", now, session, now + TimeSpan.FromDays(10)), session));
        }

        var onTokens = revocation is Revocation.TokensByAuthorization or Revocation.TokensBySubject or Revocation.TokensByAuthorizations;
        var changed = revocation switch
        {
            Revocation.TokensByAuthorization => tokens.Where(token => token.Session == sessions[0]).Select(token => token.Id),
            Revocation.TokensBySubject or Revocation.TokensByAuthorizations => tokens.Select(token => token.Id),
            _ => sessions,
        };
        var ordered = changed.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();
        var held = ordered[position switch { Position.First => 0, Position.Middle => ordered.Count / 2, _ => ordered.Count - 1 }];
        var below = ordered.TakeWhile(id => id != held).ToHashSet();
        var above = ordered.SkipWhile(id => id != held).Skip(1).ToHashSet();
        var (table, otherTable, other) = onTokens
            ? ("tokens", "authorizations", (IEnumerable<Guid>)sessions)
            : ("authorizations", "tokens", tokens.Select(token => token.Id));

        await using var holder = await Held.BeginAsync(database.Identity);
        await holder.IdsAsync($"select id from identity.{table} where id = @id for update", ("id", held));

        var connectionString = Rows.Named(database, "revoke-order");
        var gate = new StatementGate();
        await using var module = Module(connectionString, new FakeTimeProvider(now), configure: gate.AddTo);
        var revoking = module.InUnitOfWorkAsync(services => RevokeAsync(services, revocation, subject, sessions));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(connectionString));

        Assert.Equal(above.Order(), (await Rows.LockableAsync(database, table, "share", ordered)).Order());
        // FOR KEY SHARE conflicts only with FOR UPDATE (PostgreSQL 17, 13.3.2, Table 13.3).
        if (onTokens)
            Assert.Equal(below.Order(), (await Rows.LockableAsync(database, table, "key share", below)).Order());
        else
            Assert.Empty(await Rows.LockableAsync(database, table, "key share", below));
        Assert.Equal(other.Order(), (await Rows.LockableAsync(database, otherTable, "update", other)).Order());

        await holder.DisposeAsync();
        await revoking.WaitAsync(Patience, cancellationToken);

        foreach (var id in ordered)
            Assert.Equal("revoked", onTokens ? await Rows.TokenStatusAsync(database, id) : await Rows.AuthorizationStatusAsync(database, id));
        Statements.AssertOnLockedIdentifiers(Assert.Single(gate.Statements, statement => Markers.UpdatesTokens(statement.Text) || Markers.UpdatesAuthorizations(statement.Text)));
    }

    /// <summary>
    /// ADR-ARCH-061 decision 8, "revokes it if it is still valid": the status is read under the lock. An
    /// authorization revoked before, and one another transaction revokes while this one waits for it, keep
    /// the version that revoked them; the valid one is revoked.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision8_ARevocationOfValidAuthorizationsLeavesARevokedOneUnwritten()
    {
        var now = NowToTheMicrosecond();
        var subject = Guid.NewGuid().ToString();
        var revoked = await Rows.AuthorizationAsync(database, subject, "revoked", now);
        var meanwhile = await Rows.AuthorizationAsync(database, subject, "valid", now);
        var valid = await Rows.AuthorizationAsync(database, subject, "valid", now);
        var revokedVersion = await VersionAsync(revoked);
        var connectionString = Rows.Named(database, "revoke-valid");
        await using var module = Module(connectionString, new FakeTimeProvider(now));

        Task<long> revoking;
        await using (var other = new NpgsqlConnection(database.Identity))
        {
            await other.OpenAsync(TestContext.Current.CancellationToken);
            await using var transaction = await other.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using var end = new NpgsqlCommand("update identity.authorizations set status = 'revoked' where id = @id", other, transaction);
            end.Parameters.AddWithValue("id", meanwhile);
            await end.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

            revoking = module.InUnitOfWorkAsync(services => Rows.Authorizations(services)
                .RevokeValidByIdsAsync([revoked.ToString(), meanwhile.ToString(), valid.ToString()], TestContext.Current.CancellationToken).AsTask());
            await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(connectionString));
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        var count = await revoking.WaitAsync(Patience, TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(revokedVersion, await VersionAsync(revoked));
        Assert.NotEqual(await VersionAsync(valid), await VersionAsync(meanwhile));
        foreach (var id in new[] { revoked, meanwhile, valid })
            Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, id));

        // The transaction that wrote the row's current version.
        async Task<string> VersionAsync(Guid id) =>
            Assert.Single(await database.ReadAsSuperuserAsync("select xmin::text from identity.authorizations where id = @id", ("id", id)));
    }

    private static async Task RevokeAsync(IServiceProvider services, Revocation revocation, string subject, List<Guid> sessions)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        switch (revocation)
        {
            case Revocation.TokensByAuthorization:
                await Rows.Tokens(services).RevokeByAuthorizationIdAsync(sessions[0].ToString(), cancellationToken);
                break;
            case Revocation.TokensBySubject:
                await Rows.Tokens(services).RevokeBySubjectAsync(subject, cancellationToken);
                break;
            case Revocation.TokensByAuthorizations:
                await Rows.Tokens(services).RevokeByAuthorizationIdsAsync([.. sessions.Select(id => id.ToString())], cancellationToken);
                break;
            case Revocation.AuthorizationsBySubject:
                await Rows.Authorizations(services).RevokeBySubjectAsync(subject, cancellationToken);
                break;
            case Revocation.AuthorizationsByIdentifiers:
                await Rows.Authorizations(services).RevokeByIdsAsync([.. sessions.Select(id => id.ToString())], cancellationToken);
                break;
            case Revocation.ValidAuthorizationsByIdentifiers:
                await Rows.Authorizations(services).RevokeValidByIdsAsync([.. sessions.Select(id => id.ToString())], cancellationToken);
                break;
            case Revocation.AuthorizationsFromASession:
                Assert.True(await Rows.Authorizations(services).RevokeFromSessionAsync(
                    sessions[1], subject, static _ => true, sessions, cancellationToken));
                break;
        }
    }
}

/// <summary>
/// The prune locks its rows in ascending identifier, on the changed table only (ADR-ARCH-061 decisions 3
/// and 4, #356 Done when 2). Paused right after each phase's locking statement and before its
/// <c>delete</c>: the rows the phase selected are locked, the rows that survive the run and the other table's
/// rows are free; and the selected rows are held <c>for update</c>, since <c>for key share skip locked</c>,
/// which conflicts only with <c>for update</c> (PostgreSQL 17, 13.3.2, Table 13.3), takes none of them.
/// <c>skip locked</c> never waits, so the order in which it locks is read from the plan of
/// the statement as sent: <c>LockRows</c> under <c>Limit</c>, over rows ordered by identifier (PostgreSQL,
/// "The Locking Clause": the rows are sorted, then locked).
/// </summary>
[Collection(OldEntries.Name)]
public sealed class PruneLockOrderTests(IdentityDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_061_ThePruneLocksItsRowsInAscendingIdentifierOnTheChangedTableOnly()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        var kept = await Rows.AuthorizationAsync(database, subject, "valid", old);
        var permanent = await Rows.AuthorizationAsync(database, subject, "valid", old, "permanent");
        var survivingTokens = new[]
        {
            await Rows.TokenAsync(database, subject, "valid", now, kept, now + TimeSpan.FromDays(10)),
            await Rows.TokenAsync(database, subject, "valid", now, kept, now + TimeSpan.FromDays(10)),
        };
        var prunedTokens = new List<Guid>();
        var prunedAuthorizations = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            prunedTokens.Add(await Rows.TokenAsync(database, subject, "revoked", old, null, now + TimeSpan.FromDays(10)));
            prunedAuthorizations.Add(await Rows.AuthorizationAsync(database, subject, "revoked", old));
        }

        Guid[] survivingAuthorizations = [kept, permanent];
        var gate = new StatementGate();
        var tokenDelete = gate.PauseBefore(Markers.DeletesTokens);
        var authorizationDelete = gate.PauseBefore(Markers.DeletesAuthorizations);
        await using var module = Module(database.Identity, new FakeTimeProvider(now), configure: gate.AddTo);

        var pruning = Prune.RunAsync(module);

        await tokenDelete.Reached;
        Assert.Empty(await Rows.LockableAsync(database, "tokens", "share", prunedTokens));
        Assert.Empty(await Rows.LockableAsync(database, "tokens", "key share", prunedTokens));
        Assert.Equal(survivingTokens.Order(), (await Rows.LockableAsync(database, "tokens", "share", survivingTokens)).Order());
        Assert.Equal(
            prunedAuthorizations.Concat(survivingAuthorizations).Order(),
            (await Rows.LockableAsync(database, "authorizations", "update", prunedAuthorizations.Concat(survivingAuthorizations))).Order());
        await AssertLocksInIdentifierOrderAsync(Assert.Single(gate.Containing(Markers.PruneTokens)), "pk_tokens", "t");
        tokenDelete.Release();

        await authorizationDelete.Reached;
        Assert.Empty(await Rows.LockableAsync(database, "authorizations", "share", prunedAuthorizations));
        Assert.Empty(await Rows.LockableAsync(database, "authorizations", "key share", prunedAuthorizations));
        Assert.Equal(survivingAuthorizations.Order(), (await Rows.LockableAsync(database, "authorizations", "share", survivingAuthorizations)).Order());
        Assert.Equal(survivingTokens.Order(), (await Rows.LockableAsync(database, "tokens", "update", survivingTokens)).Order());
        await AssertLocksInIdentifierOrderAsync(Assert.Single(gate.Containing(Markers.PruneAuthorizations)), "pk_authorizations", "a");
        authorizationDelete.Release();

        await pruning.WaitAsync(Patience, cancellationToken);
        var deletes = gate.Statements.Where(statement => Markers.DeletesTokens(statement.Text) || Markers.DeletesAuthorizations(statement.Text)).ToList();
        Assert.Equal(2, deletes.Count);
        Assert.All(deletes, Statements.AssertOnLockedIdentifiers);
        foreach (var token in prunedTokens)
            Assert.Null(await Rows.TokenStatusAsync(database, token));
        foreach (var authorization in prunedAuthorizations)
            Assert.Null(await Rows.AuthorizationStatusAsync(database, authorization));
        foreach (var token in survivingTokens)
            Assert.NotNull(await Rows.TokenStatusAsync(database, token));
        foreach (var authorization in survivingAuthorizations)
            Assert.NotNull(await Rows.AuthorizationStatusAsync(database, authorization));
    }

    /// <summary>
    /// The plan of <paramref name="statement"/>, as sent with its parameters: <c>Limit</c>, then
    /// <c>LockRows</c> under it, then the rows ordered by <c>&lt;alias&gt;.id</c>, by a sort on it or a forward
    /// scan of the primary key.
    /// </summary>
    private async Task AssertLocksInIdentifierOrderAsync(Statement statement, string primaryKey, string alias)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Identity);
        await connection.OpenAsync(cancellationToken);
        await using var explain = new NpgsqlCommand($"explain {statement.Text}", connection);
        foreach (var parameter in statement.Parameters)
            explain.Parameters.Add(parameter.Clone());
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                plan.Add(reader.GetString(0));
        }

        var text = string.Join('\n', plan);
        var limit = plan.FindIndex(line => line.Contains("Limit", StringComparison.Ordinal));
        var lockRows = plan.FindIndex(line => line.Contains("LockRows", StringComparison.Ordinal));
        Assert.True(limit >= 0 && lockRows > limit, text);
        var ordered = plan.Skip(lockRows + 1).FirstOrDefault(line =>
            line.Contains($"Sort Key: {alias}.id", StringComparison.Ordinal)
            || (line.Contains($"Index Scan using {primaryKey}", StringComparison.Ordinal) && !line.Contains("Backward", StringComparison.Ordinal))
            || line.Contains($"Index Only Scan using {primaryKey}", StringComparison.Ordinal));
        Assert.True(ordered is not null, text);
    }
}
