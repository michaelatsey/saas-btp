using Microsoft.Extensions.Time.Testing;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The module's scheduler run once, outside the host in process, which runs none of its own (contract.md §5): for the tests
/// whose host does not serve it, its erasures' and a recovery's effect.
/// </summary>
internal static class SchedulerRuns
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Runs the module's scheduler once at <paramref name="now"/>, on the database of <paramref name="identity"/>, every job
    /// in its order, and returns once the last one has committed: a used factor proof seeded before the run, which that job
    /// erases, is gone.
    /// </summary>
    /// <param name="identity">The connection string of the module's role.</param>
    /// <param name="superuser">The superuser's, for the seed and its read.</param>
    /// <param name="now">The host's time.</param>
    public static async Task RunOnceAsync(string identity, string superuser, DateTimeOffset now)
    {
        var (proof, email) = (Guid.CreateVersion7(), $"proof.{Guid.NewGuid():N}@example.ci");
        var account = await IdentityAccounts.SeedAsync(superuser, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()));
        await ExecuteAsync(
            superuser,
            """
            insert into identity.factor_proofs (id, account_id, session_id, operation, proved_at, used_at)
            values (@id, @account, @id, 'removeFactor', @at, @at)
            """,
            ("id", proof), ("account", account), ("at", now));

        // The first run comes a minute after the start (Scheduler.Period).
        var clock = new FakeTimeProvider(now - TimeSpan.FromMinutes(1));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddIdentityModule(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:SaasBtp"] = identity,
                ["Contacts:Destinations:0"] = "+225",
            })
            .Build());
        await using var provider = services.BuildServiceProvider();
        var scheduler = Assert.Single(provider.GetServices<IHostedService>(), service => service.GetType().Name == "Scheduler");
        await scheduler.StartAsync(Token);
        try
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await ContactAdditionTests.Bench.UntilAsync(async () => !await ExistsAsync(superuser, proof));
        }
        finally
        {
            await scheduler.StopAsync(Token);
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<bool> ExistsAsync(string connectionString, Guid proof)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand("select exists (select 1 from identity.factor_proofs where id = @id)", connection);
        command.Parameters.AddWithValue("id", proof);
        return (bool)(await command.ExecuteScalarAsync(Token))!;
    }
}
