using Npgsql;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// The lock on a person's rights, <c>access.rights_key</c> and <c>access.hold_rights</c> (ADR-ARCH-096 decision 1): the shared
/// lock on what the offered roles allow, <c>(96, 0)</c>, then the shared lock on the person's rights, <c>(95, key)</c>.
/// </summary>
/// <remarks>
/// The tests of this class run one after another, and no other class takes these locks: an exclusive <c>(96, 0)</c> held by
/// one of them blocks no other test.
/// </remarks>
public sealed class RightsLockTests(AccessDatabase database)
{
    [Theory]
    [InlineData("00000000-0000-7000-8000-000000000000", 0)]
    [InlineData("0199aaaa-bbbb-7ccc-8ddd-eeee00000001", 1)]
    [InlineData("0199aaaa-bbbb-7ccc-8ddd-eeee7fffffff", int.MaxValue)]
    [InlineData("0199aaaa-bbbb-7ccc-8ddd-eeee80000000", int.MinValue)]
    [InlineData("0199aaaa-bbbb-7ccc-8ddd-eeeeffffffff", -1)]
    public async Task Adr096_TheKeyIsTheLastFourBytesOfTheProfile(string profile, int key)
    {
        await using var session = await database.AsAsync(null);

        Assert.Equal(key, await session.ScalarAsync<int>("select access.rights_key(@id)", ("id", Guid.Parse(profile))));
    }

    [Fact]
    public async Task Adr096_ThePersonHoldsBothLocksSharedUntilTheTransactionEnds()
    {
        var founder = await Founding.CommitAsync(database);
        await using var session = await database.AsAsync(founder.UserId);

        Assert.True(await session.HoldRightsAsync());

        var process = await ProcessOfAsync(session);
        Assert.Equal(["95:" + KeyOf(founder) + ":ShareLock:true", "96:0:ShareLock:true"], await LocksAsync(process));

        // Shared: another act of the same person goes on beside this one.
        await using (var beside = await database.AsAsync(founder.UserId))
        {
            Assert.True(await beside.HoldRightsAsync());
        }

        await session.RollbackAsync();
        Assert.Empty(await LocksAsync(process));
    }

    [Fact]
    public async Task Adr096_WithoutAProfileTheAnswerIsFalseAndNoPersonIsLocked()
    {
        foreach (var subject in new Guid?[] { Guid.NewGuid(), null })
        {
            await using var session = await database.AsAsync(subject);

            Assert.False(await session.HoldRightsAsync());
            Assert.Equal(["96:0:ShareLock:true"], await LocksAsync(await ProcessOfAsync(session)));
        }
    }

    /// <summary>The offered roles' key comes first: while it waits, the person's is neither held nor asked.</summary>
    [Fact]
    public async Task Adr096_ItWaitsForTheOfferedRolesBeforeThePerson()
    {
        var founder = await Founding.CommitAsync(database);
        await using var script = await Session.BeginAsync(database.Superuser, subject: null);
        await script.ExecuteAsync("select pg_advisory_xact_lock(96, 0)");
        await using var session = await database.AsAsync(founder.UserId);
        var process = await ProcessOfAsync(session);

        var holding = session.HoldRightsAsync();
        await WaitingAsync(process);
        Assert.Equal(["96:0:ShareLock:false"], await LocksAsync(process));

        await script.RollbackAsync();
        Assert.True(await holding);
    }

    /// <summary>
    /// A withdrawal committed first is seen by the question asked in a later statement (INV-ACCESS-14); another person does
    /// not wait for it.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_14_AnActWaitsForTheWithdrawalUnderWayAndSeesIt()
    {
        var founder = await Founding.CommitAsync(database);
        var other = await Founding.CommitAsync(database);
        await using var withdrawal = await Session.BeginAsync(database.Superuser, subject: null);
        await withdrawal.ExecuteAsync("select pg_advisory_xact_lock_shared(96, 0)");
        await withdrawal.ExecuteAsync("select pg_advisory_xact_lock(95, access.rights_key(@id))", ("id", founder.ProfileId));
        await withdrawal.ExecuteAsync("update access.workspace_accesses set ended_at = now() where id = @id", ("id", founder.AccessId));

        await using (var beside = await database.AsAsync(other.UserId))
        {
            Assert.True(await beside.HoldRightsAsync());
        }

        await using var act = await database.AsAsync(founder.UserId);
        var process = await ProcessOfAsync(act);
        var holding = act.HoldRightsAsync();
        await WaitingAsync(process);
        await withdrawal.CommitAsync();

        Assert.True(await holding);
        Assert.False(await act.MayInWorkspaceAsync("create_site", founder.WorkspaceId));
    }

    private static int KeyOf(Founding founding) =>
        unchecked((int)Convert.ToUInt32(founding.ProfileId.ToString("N")[^8..], 16));

    private static Task<int> ProcessOfAsync(Session session) => session.ScalarAsync<int>("select pg_backend_pid()");

    /// <summary>The two-integer advisory locks of <paramref name="process"/>: class, key as a signed integer, mode, granted.</summary>
    private async Task<List<string>> LocksAsync(int process)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            select classid::bigint || ':' || objid::bigint::bit(32)::integer || ':' || mode || ':' || granted
            from pg_locks
            where locktype = 'advisory' and objsubid = 2 and pid = @pid
            order by classid
            """,
            connection);
        command.Parameters.AddWithValue("pid", process);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var locks = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            locks.Add(reader.GetString(0));
        }

        return locks;
    }

    private async Task WaitingAsync(int process)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!(await LocksAsync(process)).Any(held => held.EndsWith(":false", StringComparison.Ordinal)))
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}
