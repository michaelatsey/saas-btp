using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Limits.DailyCountsHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// The daily ceiling held before it is counted (#395): <see cref="IDailyCeilingStore.HoldAsync"/> locks the
/// day's row and reads the instant once it is held, writing no count; <see cref="IDailyCeilingStore.CountHeldAsync"/>
/// counts it in the one statement <see cref="IDailyCeilingStore.CountAsync"/> runs;
/// <see cref="IDailyCeilingStore.MarkHeldAsync"/> marks only a threshold newly reached, with no statement
/// otherwise; <see cref="IDailyCeilingStore.ReachedUntilAsync"/> says until when the ceiling refuses.
/// </summary>
[Collection(DailyCountsTable.Name)]
public sealed class DailyCeilingHoldTests(IdentityDatabase database)
{
    [Fact]
    public async Task AHoldReadsTheCountAndTheInstantAndCountsNothing()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 3);
        var clock = new FakeTimeProvider(At.AddTicks(7));
        await using var module = Module(database.Identity, clock, sms: 10);

        var held = await module.InUnitOfWorkAsync(services => Store(services).HoldAsync(ContactKind.Phone, Token));

        Assert.Equal(new HeldCount(ContactKind.Phone, Today, At, 3, 10, HalfMarked: false, FullMarked: false), held);
        Assert.Equal(NextMidnight, held.ResetsAt);
        Assert.Equal([(Today, 3)], (await TableAsync(database)).Select(row => (row.Day, row.Count)));
    }

    [Fact]
    public async Task AHeldCountIsCountedAtTheInstantItWasHeld()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 4);
        var clock = new FakeTimeProvider(At);
        await using var module = Module(database.Identity, clock, sms: 10);

        var counted = await module.InUnitOfWorkAsync(async services =>
        {
            var held = await Store(services).HoldAsync(ContactKind.Phone, Token);
            clock.Advance(TimeSpan.FromMinutes(5));
            return await Store(services).CountHeldAsync(held, Token);
        });

        Assert.Same(CeilingCount.Counted.Instance, counted);
        var row = await RowAsync(database, "sms", Today);
        Assert.Equal((5, (DateTimeOffset?)At, (DateTimeOffset?)null), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
    }

    [Fact]
    public async Task MarkingAHeldCountMarksOnlyANewThresholdAndCountsNothing()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 6, halfReachedAt: At.AddHours(-1));
        var commands = new Updates();
        await using var module = Module(database.Identity, new FakeTimeProvider(At), sms: 6, configure: commands.AddTo);

        await module.InUnitOfWorkAsync(async services =>
        {
            var held = await Store(services).HoldAsync(ContactKind.Phone, Token);
            await Store(services).MarkHeldAsync(held, Token);
        });

        var row = await RowAsync(database, "sms", Today);
        Assert.Equal((6, (DateTimeOffset?)At.AddHours(-1), (DateTimeOffset?)At), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
        Assert.Equal(1, commands.Count);
    }

    [Fact]
    public async Task MarkingAHeldCountWithNoNewThresholdRunsNoStatement()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 1);
        var commands = new Updates();
        await using var module = Module(database.Identity, new FakeTimeProvider(At), sms: 10, configure: commands.AddTo);

        await module.InUnitOfWorkAsync(async services =>
        {
            var held = await Store(services).HoldAsync(ContactKind.Phone, Token);
            await Store(services).MarkHeldAsync(held, Token);
        });

        Assert.Equal(0, commands.Count);
        var row = await RowAsync(database, "sms", Today);
        Assert.Equal((1, (DateTimeOffset?)null, (DateTimeOffset?)null), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
    }

    [Fact]
    public async Task AtTheCeilingTheRefusalLastsUntilMidnightAndMarksTheCeiling()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today, 3);
        await using var module = Module(database.Identity, new FakeTimeProvider(At), email: 3);

        var until = await module.InUnitOfWorkAsync(services => Store(services).ReachedUntilAsync(ContactKind.Email, Token));

        Assert.Equal(NextMidnight, until);
        var row = await RowAsync(database, "email", Today);
        Assert.Equal((3, (DateTimeOffset?)At, (DateTimeOffset?)At), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
    }

    [Fact]
    public async Task UnderTheCeilingNothingRefuses()
    {
        await EmptyTableAsync(database);
        await using var module = Module(database.Identity, new FakeTimeProvider(At), email: 3);

        var until = await module.InUnitOfWorkAsync(services => Store(services).ReachedUntilAsync(ContactKind.Email, Token));

        Assert.Null(until);
        Assert.Equal([(Today, 0)], (await TableAsync(database)).Select(row => (row.Day, row.Count)));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IDailyCeilingStore Store(IServiceProvider services) => services.GetRequiredService<IDailyCeilingStore>();

    /// <summary>Counts the updates of <c>identity.daily_code_counts</c>.</summary>
    private sealed class Updates : DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("update identity.daily_code_counts", StringComparison.Ordinal))
                Interlocked.Increment(ref _count);

            return ValueTask.FromResult(result);
        }

        public void AddTo(IServiceCollection services) =>
            services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
    }
}
