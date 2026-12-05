using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// The tests that read or write <c>identity.daily_code_counts</c> as a whole: its key is the route and
/// the day alone, and the alert and pruning jobs read across the whole table, so these tests run one at
/// a time, each emptying the table first.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DailyCountsTable
{
    public const string Name = "daily_code_counts, whole table";
}

/// <summary>One row of <c>identity.daily_code_counts</c>, as the container's superuser reads it.</summary>
internal sealed record DailyCountRow(
    string Route,
    DateOnly Day,
    int Count,
    DateTimeOffset? HalfReachedAt,
    DateTimeOffset? FullReachedAt,
    DateTimeOffset? HalfAlertedAt,
    DateTimeOffset? FullAlertedAt);

/// <summary>What the daily ceiling's tests share.</summary>
internal static class DailyCountsHarness
{
    /// <summary>A moment of the day the tests count on, at the clock's resolution.</summary>
    public static readonly DateTimeOffset At = new(2026, 12, 5, 9, 30, 0, TimeSpan.Zero);

    public static readonly DateOnly Today = DateOnly.FromDateTime(At.UtcDateTime);

    /// <summary>The midnight UTC that ends <see cref="Today"/>.</summary>
    public static readonly DateTimeOffset NextMidnight = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The module on <paramref name="connectionString"/>, on <paramref name="clock"/>, with the
    /// ceilings given (the defaults when null), and <paramref name="configure"/> after the module.
    /// </summary>
    public static ModuleServices Module(
        string connectionString,
        TimeProvider clock,
        int? sms = null,
        int? email = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configure = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["CodeCeilings:Sms"] = sms?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["CodeCeilings:Email"] = email?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            values[key] = value;

        return ModuleServices.Start(connectionString, configure, clock, values);
    }

    /// <summary>Counts one code request on <paramref name="route"/> in a unit of work of its own, which commits.</summary>
    public static Task<CeilingCount> CountAsync(ModuleServices module, ContactKind route) =>
        module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IDailyCeilingStore>().CountAsync(route, TestContext.Current.CancellationToken));

    /// <summary>Deletes every row, as <c>saasbtp_identity</c>.</summary>
    public static Task<int> EmptyTableAsync(IdentityDatabase database) =>
        IdentityDatabase.ExecuteAsync(database.Identity, "delete from identity.daily_code_counts");

    /// <summary>Writes a row, committed, as <c>saasbtp_identity</c>.</summary>
    public static Task<int> InsertAsync(
        IdentityDatabase database,
        string route,
        DateOnly day,
        int count,
        DateTimeOffset? halfReachedAt = null,
        DateTimeOffset? fullReachedAt = null,
        DateTimeOffset? halfAlertedAt = null,
        DateTimeOffset? fullAlertedAt = null) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.daily_code_counts
              (route, day, code_count, half_reached_at, full_reached_at, half_alerted_at, full_alerted_at)
            values (@route, @day, @count, @half, @full, @halfAlerted, @fullAlerted)
            """,
            ("route", route),
            ("day", day),
            ("count", count),
            ("half", halfReachedAt?.ToUniversalTime()),
            ("full", fullReachedAt?.ToUniversalTime()),
            ("halfAlerted", halfAlertedAt?.ToUniversalTime()),
            ("fullAlerted", fullAlertedAt?.ToUniversalTime()));

    /// <summary>Every row, in order of day then route, as the container's superuser.</summary>
    public static async Task<List<DailyCountRow>> TableAsync(IdentityDatabase database)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            select route, day, code_count, half_reached_at, full_reached_at, half_alerted_at, full_alerted_at
            from identity.daily_code_counts order by day, route
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<DailyCountRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new DailyCountRow(
                reader.GetString(0),
                reader.GetFieldValue<DateOnly>(1),
                reader.GetInt32(2),
                Moment(reader, 3),
                Moment(reader, 4),
                Moment(reader, 5),
                Moment(reader, 6)));
        }

        return rows;
    }

    /// <summary>The row of <paramref name="route"/> on <paramref name="day"/>, or null.</summary>
    public static async Task<DailyCountRow?> RowAsync(IdentityDatabase database, string route, DateOnly day) =>
        (await TableAsync(database)).SingleOrDefault(row => row.Route == route && row.Day == day);

    /// <summary>
    /// Returns once a backend of <paramref name="applicationName"/> waits on a lock, as the container's
    /// superuser reads <c>pg_stat_activity</c>; fails the test after the scheduler's patience.
    /// </summary>
    public static async Task WaitUntilBlockedAsync(IdentityDatabase database, string applicationName)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTimeOffset.UtcNow + Scheduling.SchedulerHarness.Patience;
        while (true)
        {
            var waiting = await database.ReadAsSuperuserAsync(
                "select pid::text from pg_stat_activity where application_name = @name and wait_event_type = 'Lock'",
                ("name", applicationName));
            if (waiting.Count > 0)
                return;
            Assert.True(DateTimeOffset.UtcNow < deadline, $"No backend of {applicationName} waited on a lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
        }
    }

    /// <summary>A fake clock at <paramref name="at"/> (<see cref="At"/> by default).</summary>
    public static FakeTimeProvider Clock(DateTimeOffset? at = null) => new(at ?? At);

    /// <summary>The ceilings the module uses by default (ADR-ARCH-055 decision 5).</summary>
    public static (int Sms, int Email) Defaults => (CodeCeilingsOptions.DefaultSms, CodeCeilingsOptions.DefaultEmail);

    private static DateTimeOffset? Moment(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : new DateTimeOffset(reader.GetFieldValue<DateTime>(ordinal), TimeSpan.Zero);
}
