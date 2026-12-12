using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// An authorization whose code was never exchanged is revoked, then left to the pruning (ADR-ARCH-059
/// decision 4), even when both are due in one run, as after an outage longer than the pruning's 14 days,
/// and even when the revocation fails: the pruning then waits for the next run.
/// It runs alone (<see cref="WholeTables"/>), since a run of both jobs reads every row of the database.
/// </summary>
[Collection(WholeTables.Name)]
public sealed class UnredeemedAuthorizationOrderTests(IdentityDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_059_Decision4_AnAuthorizationOldEnoughToBePrunedIsRevokedFirst()
    {
        var (session, code, now) = await OldUnredeemedAsync();
        var gate = new StatementGate();
        await using var module = OpenIddictJobs(now, gate);
        var prune = gate.PauseBefore(Markers.PruneTokens);

        var run = SchedulerOf(module).RunOnceAsync(TestContext.Current.CancellationToken);
        await prune.Reached;
        // Read by another connection: the revocation is committed before the pruning deletes anything.
        var status = await Rows.AuthorizationStatusAsync(database, session);
        prune.Release();
        await run.WaitAsync(Patience, TestContext.Current.CancellationToken);

        Assert.Equal("revoked", status);
        Assert.Null(await Rows.AuthorizationStatusAsync(database, session));
        Assert.Null(await Rows.TokenStatusAsync(database, code));
    }

    /// <summary>
    /// The maintainer's arbitration on #272: in a run where the revocation fails, the pruning does not run,
    /// so the authorization and its code are kept; the next run revokes it, then prunes it.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision4_AFailedRevocationHoldsThePruningBackUntilTheNextRun()
    {
        var (session, code, now) = await OldUnredeemedAsync();
        var gate = new StatementGate();
        var logs = new CapturingLoggerProvider();
        await using var module = OpenIddictJobs(now, gate, logs);
        gate.RewriteOnce(
            text => text.Contains("-- saasbtp: find an unredeemed authorization", StringComparison.Ordinal),
            _ => "do $$ begin raise exception 'injected failure' using errcode = '40P01'; end $$");

        await SchedulerOf(module).RunOnceAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken);

        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal("valid", await Rows.TokenStatusAsync(database, code));
        Assert.Empty(gate.Containing(Markers.PruneTokens));
        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error && entry.Category == typeof(Scheduler).FullName);
        Assert.Contains(error.State, pair => pair.Value == nameof(UnredeemedAuthorizationRevocation));

        var prune = gate.PauseBefore(Markers.PruneTokens);
        var next = SchedulerOf(module).RunOnceAsync(TestContext.Current.CancellationToken);
        await prune.Reached;
        var status = await Rows.AuthorizationStatusAsync(database, session);
        prune.Release();
        await next.WaitAsync(Patience, TestContext.Current.CancellationToken);

        Assert.Equal("revoked", status);
        Assert.Null(await Rows.AuthorizationStatusAsync(database, session));
        Assert.Null(await Rows.TokenStatusAsync(database, code));
    }

    /// <summary>A valid authorization 20 days old whose code expired unexchanged, alone among the old rows.</summary>
    private async Task<(Guid Session, Guid Code, DateTimeOffset Now)> OldUnredeemedAsync()
    {
        await Prune.ClearAsync(database);
        var now = NowToTheMicrosecond();
        var created = now - Rows.Old;
        var subject = Guid.NewGuid().ToString();
        var session = await Rows.AuthorizationAsync(database, subject, "valid", created);
        var code = await Rows.TokenAsync(database, subject, "valid", created, session, created + TimeSpan.FromMinutes(5));
        await IdentityDatabase.ExecuteAsync(database.Identity, "update identity.tokens set type = @type where id = @id", ("type", CodeType), ("id", code));
        return (session, code, now);
    }

    /// <summary>The module with the scheduler's two OpenIddict jobs only, as and in the order it registers them.</summary>
    private ModuleServices OpenIddictJobs(DateTimeOffset now, StatementGate gate, CapturingLoggerProvider? logs = null) =>
        Module(database.Identity, new FakeTimeProvider(now), logs, services =>
        {
            foreach (var other in services.Where(service => service.ImplementationInstance is ScheduledJob job
                         && job.Name is not (nameof(OpenIddictPruning) or nameof(UnredeemedAuthorizationRevocation))).ToList())
                services.Remove(other);
            gate.AddTo(services);
        });
}
