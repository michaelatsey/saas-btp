using SaasBtp.Testing;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// A founder may create a site whenever they founded, with nothing to set: before the script that writes the offered roles,
/// while it runs, or after (contract.md BP-006 §7, INV-ACCESS-12; ADR-ARCH-095 section 4). The foundings are the rows that the
/// API writes, as <c>saasbtp_api</c>, on a database of the test's own.
/// </summary>
public sealed class FounderMigrationTests
{
    /// <summary>
    /// The scripts that this rule comes with, and the later one that calls their functions, left out of the first run.
    /// </summary>
    private static readonly string[] Later =
    [
        "0023__access__create_roles.sql",
        "0024__access__create_permission_functions.sql",
        "0025__site__create_sites.sql",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BP006_AC_01_INV_ACCESS_12_AFounderFromBeforeDuringOrAfterTheScriptMayCreateASite()
    {
        await using var database = await RolesDatabase.StartAsync(Token);
        var first = await Runner.RunAsync(
            database.MigratorConnectionString,
            [.. AuthCoupledScripts.FileNames.Concat(Later).SelectMany(name => new[] { Runner.ExcludeArgument, name })],
            Token);
        Assert.True(first.ExitCode == 0, first.Output);

        var before = Founding.New();
        await using (var session = await Session.BeginAsync(database.ApiConnectionString, before.UserId))
        {
            await before.InsertAsync(session);
            await session.CommitAsync();
        }

        // Two foundings are under way when the script starts.
        var committedDuring = Founding.New();
        var committedAfter = Founding.New();
        await using var during = await Session.BeginAsync(database.ApiConnectionString, committedDuring.UserId);
        await committedDuring.InsertAsync(during);
        await using var overlapping = await Session.BeginAsync(database.ApiConnectionString, committedAfter.UserId);
        await committedAfter.InsertAsync(overlapping);

        // The runner records a script in its journal at the end of the script's transaction: held there, the roles are
        // written and not committed.
        await using var hold = await Session.BeginAsync(database.SuperuserConnectionString, subject: null);
        await hold.ExecuteAsync("lock table dbup.schemaversions in share mode");
        var migration = database.MigrateAsync(Token);
        await HeldAtTheJournalAsync(hold, migration);
        await during.CommitAsync();
        Assert.False(migration.IsCompleted);
        await hold.RollbackAsync();

        var second = await migration;
        Assert.True(second.ExitCode == 0, second.Output);
        await overlapping.CommitAsync();

        var after = Founding.New();
        await using (var session = await Session.BeginAsync(database.ApiConnectionString, after.UserId))
        {
            await after.InsertAsync(session);
            await session.CommitAsync();
        }

        foreach (var founder in new[] { before, committedDuring, committedAfter, after })
        {
            await using var session = await Session.BeginAsync(database.ApiConnectionString, founder.UserId);
            Assert.True(await session.MayInWorkspaceAsync("create_site", founder.WorkspaceId));
        }

        // Nothing was set for any of them: the offered roles are all that the scripts wrote.
        await using var superuser = await Session.BeginAsync(database.SuperuserConnectionString, subject: null);
        Assert.Equal(4L, await superuser.CountAsync("select count(*) from access.roles"));
        Assert.Equal(3L, await superuser.CountAsync("select count(*) from access.role_permissions"));
    }

    /// <summary>Waits until the runner waits for the journal's table.</summary>
    private static async Task HeldAtTheJournalAsync(Session observer, Task<RunnerResult> migration)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        while (await observer.CountAsync(
            "select count(*) from pg_locks where relation = 'dbup.schemaversions'::regclass and not granted") == 0)
        {
            Assert.False(migration.IsCompleted, "The runner ended before it was held at its journal.");
            await Task.Delay(20, timeout.Token);
        }
    }
}
