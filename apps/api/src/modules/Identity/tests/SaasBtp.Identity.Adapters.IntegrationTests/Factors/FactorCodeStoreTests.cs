using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.Factors;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Factors;

/// <summary>
/// The stronger factor on Identity's recovery-code API (ADR-ARCH-048 decision 1; #278): the manager's codes and
/// the store's rows, on the migrated database.
/// </summary>
public sealed class FactorCodeStoreTests(IdentityDatabase database)
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Identity keeps a code drawn twice once: the manager draws it again, so the ten are distinct.</summary>
    [Fact]
    public async Task ACodeDrawnTwiceInAGenerationIsDrawnAgain()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());
        string[] sequence = ["111111111111", "111111111111", .. Enumerable.Range(2, 10).Select(digit => new string((char)('0' + (digit % 10)), 12))];

        var codes = await module.InUnitOfWorkAsync(async services =>
        {
            var manager = new Repeating(services, sequence);
            var store = services.GetRequiredService<FactorCodeStore>();
            var user = await services.GetRequiredService<IdentityStoreDbContext>().Users.SingleAsync(row => row.Id == account, Token);
            store.RegisteringAt = At;
            var generated = (await manager.GenerateNewTwoFactorRecoveryCodesAsync(user, FactorCodeStore.CodeCount))!.ToList();
            await CommitAsync(services);
            return generated;
        });

        Assert.Equal(10, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(sequence.Distinct().Take(10), codes);
        Assert.Equal(["10"], await CodeRowsAsync(account));
    }

    /// <summary>The manager's own draw: 12 decimal digits.</summary>
    [Fact]
    public async Task TheCodesAreTwelveDecimalDigits()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());

        var codes = await RegisterAsync(module, account);

        Assert.Equal(10, codes.Count);
        Assert.All(codes, code => Assert.True(code.Length == 12 && code.All(char.IsAsciiDigit), "Not 12 digits."));
        Assert.Equal(10, await CountAsync(module, account));
    }

    /// <summary>
    /// The store saves nothing itself: what it adds is flushed by the unit of work's commit, and a unit of work
    /// that ends without it leaves no factor.
    /// </summary>
    [Fact]
    public async Task NothingIsWrittenBeforeTheUnitOfWorkCommits()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());

        await module.InUnitOfWorkAsync(async services =>
        {
            var factors = services.GetRequiredService<SaasBtp.Identity.Features.Ports.IFactorStore>();
            Assert.Equal(10, (await factors.RegisterAsync(new(account), At, new("someone"), Token)).Count);
            Assert.Null(await factors.RemainingAsync(new(account), Token));
        });

        Assert.Equal(["0"], await CodeRowsAsync(account));
        Assert.Null(await RemainingAsync(module, account));
    }

    /// <summary>A second set is refused; so is a set of fewer than ten codes, or of ten with a repeat.</summary>
    [Fact]
    public async Task TheStoreRefusesASecondSetAndASetOfOtherThanTenDistinctCodes()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());
        string[] nine = [.. Enumerable.Range(0, 9).Select(i => $"{i:D12}")];

        await Assert.ThrowsAsync<InvalidOperationException>(() => ReplaceAsync(module, account, nine));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReplaceAsync(module, account, [.. nine, nine[0]]));
        Assert.Null(await RemainingAsync(module, account));

        await RegisterAsync(module, account);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReplaceAsync(module, account, [.. nine, "999999999999"]));
        Assert.Equal(["10"], await CodeRowsAsync(account));
    }

    /// <summary>The count is of the codes no proof has used; proving the factor is #279's and is refused here.</summary>
    [Fact]
    public async Task TheCountIsOfTheUnusedCodesAndARedemptionIsRefused()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());
        await RegisterAsync(module, account);
        await IdentityDatabase.ExecuteAsync(
            database.Superuser,
            "update identity.factor_codes set used_at = now() where id in (select c.id from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id limit 3)",
            ("id", account));

        Assert.Equal(7, await CountAsync(module, account));
        Assert.Equal(7, await RemainingAsync(module, account));
        await module.InUnitOfWorkAsync(async services =>
        {
            var user = await services.GetRequiredService<IdentityStoreDbContext>().Users.SingleAsync(row => row.Id == account, Token);
            await Assert.ThrowsAsync<NotSupportedException>(
                () => services.GetRequiredService<FactorCodeManager>().RedeemTwoFactorRecoveryCodeAsync(user, "000000000000"));
        });
    }

    private static Task<List<string>> RegisterAsync(ModuleServices module, Guid account) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var codes = (await services.GetRequiredService<SaasBtp.Identity.Features.Ports.IFactorStore>()
                .RegisterAsync(new(account), At, new("someone"), Token)).ToList();
            await CommitAsync(services);
            return codes;
        });

    private static Task ReplaceAsync(ModuleServices module, Guid account, string[] codes) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var store = services.GetRequiredService<FactorCodeStore>();
            var user = await services.GetRequiredService<IdentityStoreDbContext>().Users.SingleAsync(row => row.Id == account, Token);
            store.RegisteringAt = At;
            await store.ReplaceCodesAsync(user, codes, Token);
            await CommitAsync(services);
        });

    /// <summary>Flushes and commits, as the module's units of work do once their operation has an outcome.</summary>
    private static async Task CommitAsync(IServiceProvider services) =>
        await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);

    private static Task<int> CountAsync(ModuleServices module, Guid account) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var user = await services.GetRequiredService<IdentityStoreDbContext>().Users.SingleAsync(row => row.Id == account, Token);
            return await services.GetRequiredService<FactorCodeManager>().CountRecoveryCodesAsync(user);
        });

    private static Task<int?> RemainingAsync(ModuleServices module, Guid account) =>
        module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<SaasBtp.Identity.Features.Ports.IFactorStore>().RemainingAsync(new(account), Token));

    private Task<List<string>> CodeRowsAsync(Guid account) =>
        database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id",
            ("id", account));

    /// <summary>The manager, its draws taken from <paramref name="sequence"/> in order.</summary>
    private sealed class Repeating(IServiceProvider services, IEnumerable<string> sequence) : FactorCodeManager(
        services.GetRequiredService<FactorCodeStore>(),
        services.GetRequiredService<IOptions<IdentityOptions>>(),
        services.GetRequiredService<IPasswordHasher<AccountUser>>(),
        services.GetServices<IUserValidator<AccountUser>>(),
        services.GetServices<IPasswordValidator<AccountUser>>(),
        services.GetRequiredService<ILookupNormalizer>(),
        services.GetRequiredService<IdentityErrorDescriber>(),
        services,
        services.GetRequiredService<ILogger<UserManager<AccountUser>>>())
    {
        private readonly IEnumerator<string> _draws = sequence.GetEnumerator();

        protected override string Draw() => _draws.MoveNext() ? _draws.Current : throw new InvalidOperationException("No draw left.");
    }
}
