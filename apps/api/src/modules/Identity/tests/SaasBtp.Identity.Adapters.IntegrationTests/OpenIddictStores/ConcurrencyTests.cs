using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;

/// <summary>How a revocation reaches its sessions (ADR-ARCH-061 decisions 2 and 5).</summary>
public enum RevocationKind
{
    /// <summary>One session: its tokens, (f), then its one authorization, (g), last, with no account row.</summary>
    ByAuthorization,

    /// <summary>Every session of the account: the account's row, (e), then its tokens, then its authorizations.</summary>
    BySubject,

    /// <summary>Several sessions of the account: the account's row, then their tokens in one statement, then their authorizations in one.</summary>
    BySessions,
}

/// <summary>A revocation, placed in the lock order as ADR-ARCH-061 decisions 2 and 5 place it, with a pause between (f) and (g).</summary>
internal static class Revocations
{
    public static async Task RunAsync(
        IServiceProvider services, RevocationKind kind, Guid account, IReadOnlyList<Guid> sessions, TaskCompletionSource? tokensLocked = null, Task? proceed = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var subject = account.ToString();
        var tokens = Rows.Tokens(services);
        var authorizations = Rows.Authorizations(services);

        if (kind is not RevocationKind.ByAuthorization)
            Assert.Single(await Rows.LockAccountAsync(services, account));

        switch (kind)
        {
            case RevocationKind.ByAuthorization:
                await tokens.RevokeByAuthorizationIdAsync(sessions[0].ToString(), cancellationToken);
                break;
            case RevocationKind.BySubject:
                await tokens.RevokeBySubjectAsync(subject, cancellationToken);
                break;
            case RevocationKind.BySessions:
                await tokens.RevokeByAuthorizationIdsAsync([.. sessions.Select(id => id.ToString())], cancellationToken);
                break;
        }

        tokensLocked?.TrySetResult();
        if (proceed is not null)
            await proceed.WaitAsync(Patience, cancellationToken);

        switch (kind)
        {
            case RevocationKind.ByAuthorization:
                await authorizations.RevokeByIdsAsync([sessions[0].ToString()], cancellationToken);
                break;
            case RevocationKind.BySubject:
                await authorizations.RevokeBySubjectAsync(subject, cancellationToken);
                break;
            case RevocationKind.BySessions:
                await authorizations.RevokeByIdsAsync([.. sessions.Select(id => id.ToString())], cancellationToken);
                break;
        }
    }
}

/// <summary>
/// The pruning unit of work concurrent with a revocation by authorization, by subject, and over several
/// sessions ends without a deadlock (#356 Done when 4), over sessions that each have two old redeemed tokens
/// both statements select, and a young valid token, so that the session's authorization outlives the prune.
/// (a) The revocation holds its tokens first: the prune skips them, completes, and leaves them to a later
/// run; the revocation completes. (b) The prune holds them first, paused after its token phase: the
/// revocation waits, then completes once the prune commits.
/// </summary>
[Collection(OldEntries.Name)]
public sealed class PruneAgainstRevocationTests(IdentityDatabase database)
{
    public enum Interleaving
    {
        RevocationFirst,
        PruneFirst,
    }

    public static TheoryData<RevocationKind, Interleaving> Cases()
    {
        var cases = new TheoryData<RevocationKind, Interleaving>();
        foreach (var kind in Enum.GetValues<RevocationKind>())
            foreach (var interleaving in Enum.GetValues<Interleaving>())
                cases.Add(kind, interleaving);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ADR_ARCH_061_ThePruneAndARevocationEndWithoutADeadlock(RevocationKind kind, Interleaving interleaving)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var old = now - Rows.Old;
        var account = await Rows.AccountAsync(database);
        var subject = account.ToString();
        var sessions = new List<Guid>();
        var oldTokens = new List<Guid>();
        var youngTokens = new List<Guid>();
        for (var index = 0; index < (kind is RevocationKind.ByAuthorization ? 1 : 2); index++)
        {
            var session = await Rows.AuthorizationAsync(database, subject, "valid", old);
            sessions.Add(session);
            oldTokens.Add(await Rows.TokenAsync(database, subject, "redeemed", old, session, now + TimeSpan.FromDays(10), SignInRows.CodeType));
            oldTokens.Add(await Rows.TokenAsync(database, subject, "redeemed", old, session, now + TimeSpan.FromDays(10), SignInRows.CodeType));
            youngTokens.Add(await Rows.TokenAsync(database, subject, "valid", now, session, now + TimeSpan.FromDays(10)));
        }

        var gate = new StatementGate();
        await using var pruner = Module(Rows.Named(database, "prune"), new FakeTimeProvider(now), configure: gate.AddTo);
        var revokerConnection = Rows.Named(database, "revoke");
        await using var revoker = Module(revokerConnection, new FakeTimeProvider(now));

        if (interleaving is Interleaving.RevocationFirst)
        {
            var tokensLocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var revoking = revoker.InUnitOfWorkAsync(services => Revocations.RunAsync(services, kind, account, sessions, tokensLocked, proceed.Task));
            await tokensLocked.Task.WaitAsync(Patience, cancellationToken);

            await Prune.RunAsync(pruner);
            foreach (var token in oldTokens)
                Assert.Equal("redeemed", await Rows.TokenStatusAsync(database, token));

            proceed.SetResult();
            await revoking.WaitAsync(Patience, cancellationToken);
            foreach (var token in oldTokens.Concat(youngTokens))
                Assert.Equal("revoked", await Rows.TokenStatusAsync(database, token));
            foreach (var session in sessions)
                Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));

            // The rows the prune skipped are left to a later run.
            await Prune.RunAsync(pruner);
            foreach (var token in oldTokens)
                Assert.Null(await Rows.TokenStatusAsync(database, token));
        }
        else
        {
            var afterTokenPhase = gate.PauseBefore(Markers.PruneAuthorizations);
            var pruning = Prune.RunAsync(pruner);
            await afterTokenPhase.Reached;
            Assert.Empty(await Rows.LockableAsync(database, "tokens", "share", oldTokens));

            var revoking = revoker.InUnitOfWorkAsync(services => Revocations.RunAsync(services, kind, account, sessions));
            await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(revokerConnection));
            afterTokenPhase.Release();
            await pruning.WaitAsync(Patience, cancellationToken);
            await revoking.WaitAsync(Patience, cancellationToken);

            foreach (var token in oldTokens)
                Assert.Null(await Rows.TokenStatusAsync(database, token));
        }

        foreach (var token in youngTokens)
            Assert.Equal("revoked", await Rows.TokenStatusAsync(database, token));
        foreach (var session in sessions)
            Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
    }
}

/// <summary>
/// A revocation by authorization concurrent with one over several sessions of the same account ends without
/// a deadlock (#356 Done when 4, ADR-ARCH-061 decision 2): each holds its tokens first in turn, the other
/// waits, both complete; then 20 repetitions of both at once, unpaused, over 50 tokens a session whose
/// identifiers interleave.
/// </summary>
/// <remarks>Its rows are created now, valid and unexpired: the prune never selects them.</remarks>
public sealed class RevocationAgainstRevocationTests(IdentityDatabase database)
{
    [Theory]
    [InlineData(RevocationKind.ByAuthorization)]
    [InlineData(RevocationKind.BySessions)]
    public async Task ADR_ARCH_061_ARevocationByAuthorizationAndOneOverSeveralSessionsEndWithoutADeadlock(RevocationKind first)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var now = NowToTheMicrosecond();
        var (account, sessions, tokens) = await SessionsAsync(now, tokensPerSession: 3);
        var firstConnection = Rows.Named(database, "revoke-first");
        var secondConnection = Rows.Named(database, "revoke-second");
        await using var firstModule = Module(firstConnection, new FakeTimeProvider(now));
        await using var secondModule = Module(secondConnection, new FakeTimeProvider(now));
        var second = first is RevocationKind.ByAuthorization ? RevocationKind.BySessions : RevocationKind.ByAuthorization;

        var tokensLocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRevoking = firstModule.InUnitOfWorkAsync(services => Revocations.RunAsync(services, first, account, sessions, tokensLocked, proceed.Task));
        await tokensLocked.Task.WaitAsync(Patience, cancellationToken);
        var secondRevoking = secondModule.InUnitOfWorkAsync(services => Revocations.RunAsync(services, second, account, sessions));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(secondConnection));
        proceed.SetResult();

        await Task.WhenAll(firstRevoking, secondRevoking).WaitAsync(Patience, cancellationToken);
        foreach (var token in tokens)
            Assert.Equal("revoked", await Rows.TokenStatusAsync(database, token));
        foreach (var session in sessions)
            Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
    }

    [Fact]
    public async Task ADR_ARCH_061_RepeatedConcurrentRevocationsEndWithoutADeadlock()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var now = NowToTheMicrosecond();
        await using var module = Module(database.Identity, new FakeTimeProvider(now));
        for (var repetition = 0; repetition < 20; repetition++)
        {
            var (account, sessions, tokens) = await SessionsAsync(now, tokensPerSession: 50);

            await Task.WhenAll(
                module.InUnitOfWorkAsync(services => Revocations.RunAsync(services, RevocationKind.ByAuthorization, account, sessions)),
                module.InUnitOfWorkAsync(services => Revocations.RunAsync(services, RevocationKind.BySessions, account, sessions)))
                .WaitAsync(Patience, cancellationToken);

            Assert.Equal(
                tokens.Count,
                (await database.ReadAsSuperuserAsync(
                    "select id::text from identity.tokens where id = any(@ids) and status = 'revoked'", ("ids", tokens.ToArray()))).Count);
        }
    }

    /// <summary>An account with two sessions, created now, whose tokens' identifiers interleave.</summary>
    private async Task<(Guid Account, IReadOnlyList<Guid> Sessions, IReadOnlyList<Guid> Tokens)> SessionsAsync(DateTimeOffset now, int tokensPerSession)
    {
        var account = await Rows.AccountAsync(database);
        var subject = account.ToString();
        Guid[] sessions = [await Rows.AuthorizationAsync(database, subject, "valid", now), await Rows.AuthorizationAsync(database, subject, "valid", now)];
        var ids = Enumerable.Range(0, tokensPerSession * 2).Select(_ => Guid.CreateVersion7()).ToArray();
        var owners = ids.Select((_, index) => sessions[index % 2]).ToArray();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.tokens (id, authorization_id, creation_date, expiration_date, status, subject, type)
            select u.id, u.authorization_id, @now, @expires, 'valid', @subject, @type
            from unnest(@ids, @owners) as u(id, authorization_id)
            """,
            ("ids", ids), ("owners", owners), ("now", now.UtcDateTime), ("expires", (now + TimeSpan.FromDays(10)).UtcDateTime), ("subject", subject),
            ("type", TokenTypeIdentifiers.RefreshToken));
        return (account, sessions, ids);
    }
}

/// <summary>
/// A refresh committing a new token while a revocation of its session waits (#356 Done when 5,
/// ADR-ARCH-061 decision 9). The refresh is made as OpenIddict 7.9.0 makes one, through the module's
/// managers, in one unit of work held open: <c>RedeemTokenEntry</c> redeems the presented token
/// (<c>OpenIddictServerHandlers.cs</c> line 2992, <c>TryRedeemAsync</c> at 3079 and 3082), then
/// <c>CreateTokenEntry</c> creates the new one (<c>OpenIddictServerHandlers.Protection.cs</c> line 1501). The
/// revocation of that session, its tokens then its authorization, waits on the redeemed token; the refresh
/// commits, then the revocation. The new token is left unrevoked; it is refused at the next refresh, which
/// is checked with the call <c>ValidateAuthorizationEntry</c> makes (<c>Protection.cs</c> lines 1389 to
/// 1448), on the authorization the new token is stored with, read through the token manager: that
/// authorization, found by its identifier, no longer has the status valid; and
/// <c>identity.session_is_active</c> answers false. The HTTP form of that refusal is #273's Done when.
/// </summary>
/// <remarks>Its rows are created now and valid: the prune never selects them.</remarks>
public sealed class RefreshAgainstRevocationTests(IdentityDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_061_ARefreshCommittedWhileItsSessionIsRevokedLeavesItsTokenUnrevokedAndTheSessionEnded()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var now = NowToTheMicrosecond();
        var account = Guid.NewGuid();
        var subject = account.ToString();
        var session = await Rows.AuthorizationAsync(database, subject, "valid", now);
        var presented = await Rows.TokenAsync(database, subject, "valid", now, session, now + TimeSpan.FromDays(14));
        Assert.True(await Authorizations.SessionIsActiveAsync(database, account, session));
        await using var refresher = Module(Rows.Named(database, "refresh"), new FakeTimeProvider(now));
        var revokerConnection = Rows.Named(database, "revoke-refresh");
        await using var revoker = Module(revokerConnection, new FakeTimeProvider(now));

        var created = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshing = refresher.InUnitOfWorkAsync(async services =>
        {
            var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
            var token = await tokens.FindByIdAsync(presented.ToString(), cancellationToken);
            Assert.NotNull(token);
            Assert.True(await tokens.TryRedeemAsync(token, cancellationToken));
            var next = await tokens.CreateAsync(
                new OpenIddictTokenDescriptor
                {
                    AuthorizationId = session.ToString(),
                    CreationDate = now,
                    ExpirationDate = now + TimeSpan.FromDays(14),
                    Status = Statuses.Valid,
                    Subject = subject,
                    Type = TokenTypeIdentifiers.RefreshToken,
                },
                cancellationToken);
            created.SetResult(Guid.Parse((await tokens.GetIdAsync(next, cancellationToken))!));
            await commit.Task.WaitAsync(Patience, cancellationToken);
        });
        var next = await created.Task.WaitAsync(Patience, cancellationToken);

        var revoking = revoker.InUnitOfWorkAsync(services => Revocations.RunAsync(services, RevocationKind.ByAuthorization, account, [session]));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(revokerConnection));
        commit.SetResult();
        await Task.WhenAll(refreshing, revoking).WaitAsync(Patience, cancellationToken);

        Assert.Equal("revoked", await Rows.TokenStatusAsync(database, presented));
        await refresher.InUnitOfWorkAsync(async services =>
        {
            // The new token, as stored: still valid, and bound to the revoked session.
            var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
            var token = await tokens.FindByIdAsync(next.ToString(), cancellationToken);
            Assert.NotNull(token);
            Assert.True(await tokens.HasStatusAsync(token, Statuses.Valid, cancellationToken));
            var authorizationId = await tokens.GetAuthorizationIdAsync(token, cancellationToken);
            Assert.NotNull(authorizationId);
            Assert.Equal(session.ToString(), authorizationId);

            // The next refresh with it is refused: its authorization no longer has the status valid.
            var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
            var authorization = await authorizations.FindByIdAsync(authorizationId, cancellationToken);
            Assert.NotNull(authorization);
            Assert.False(await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken));
        });
        Assert.False(await Authorizations.SessionIsActiveAsync(database, account, session));
    }
}
