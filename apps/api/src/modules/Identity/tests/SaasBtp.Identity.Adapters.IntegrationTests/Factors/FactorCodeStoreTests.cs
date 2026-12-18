using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.Factors;
using SaasBtp.Identity.Domain.Factors;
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

    /// <summary>The count is of the codes no proof has used.</summary>
    [Fact]
    public async Task TheCountIsOfTheUnusedCodes()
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
    }

    /// <summary>
    /// Identity's redemption through the factor's store (#279): a code matching an unused hash is used at the instant
    /// the caller sets, nothing saved before the commit; an instant left unset is refused.
    /// </summary>
    [Fact]
    public async Task ARedemptionUsesTheMatchingCodeAtTheCallersInstant()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());
        var codes = await RegisterAsync(module, account);

        await module.InUnitOfWorkAsync(async services =>
        {
            var user = await services.GetRequiredService<IdentityStoreDbContext>().Users.SingleAsync(row => row.Id == account, Token);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => services.GetRequiredService<FactorCodeManager>().RedeemTwoFactorRecoveryCodeAsync(user, codes[0]));
        });
        await module.InUnitOfWorkAsync(async services =>
        {
            var user = await services.GetRequiredService<IdentityStoreDbContext>().Users.SingleAsync(row => row.Id == account, Token);
            services.GetRequiredService<FactorCodeStore>().RedeemingAt = At;
            Assert.True((await services.GetRequiredService<FactorCodeManager>().RedeemTwoFactorRecoveryCodeAsync(user, codes[5])).Succeeded);
            await CommitAsync(services);
        });

        Assert.Equal(9, await CountAsync(module, account));
        Assert.Equal([At.ToString("O")], (await database.ReadAsSuperuserAsync(
            "select c.used_at::text from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id and c.used_at is not null",
            ("id", account))).Select(text => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime().ToString("O")));
    }

    /// <summary>
    /// A replacement (#280) keeps the factor's row and puts ten new unused codes under it, none of the former hashes;
    /// the account's modification is stamped; the former codes no longer redeem, a new one does.
    /// </summary>
    [Fact]
    public async Task AReplacementPutsTenNewCodesUnderTheSameFactorAndVoidsTheFormer()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());
        var former = await RegisterAsync(module, account);
        var factor = await FactorIdsAsync(account);
        var formerHashes = await HashesAsync(account);

        var issued = await module.InUnitOfWorkAsync(async services =>
        {
            var codes = (await Factors(services).ReplaceAsync(new(account), At.AddHours(1), new("replacer"), Token)).ToList();
            await CommitAsync(services);
            return codes;
        });

        Assert.Equal(10, issued.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(issued.Intersect(former, StringComparer.Ordinal));
        Assert.Equal(factor, await FactorIdsAsync(account));
        Assert.Equal(["10"], await CodeRowsAsync(account));
        Assert.Empty((await HashesAsync(account)).Intersect(formerHashes, StringComparer.Ordinal));
        Assert.Equal(10, await RemainingAsync(module, account));
        Assert.Equal(["replacer"], await database.ReadAsSuperuserAsync("select updated_by from identity.accounts where id = @id", ("id", account)));
        Assert.False(await RedeemAsync(module, account, former[0]));
        Assert.True(await RedeemAsync(module, account, issued[0]));
    }

    /// <summary>A removal (#280) deletes the factor's row and its codes, and stamps the account's modification.</summary>
    [Fact]
    public async Task ARemovalDeletesTheFactorAndItsCodes()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());
        await RegisterAsync(module, account);
        var factor = Assert.Single(await FactorIdsAsync(account));

        await module.InUnitOfWorkAsync(async services =>
        {
            await Factors(services).RemoveAsync(new(account), At.AddHours(1), new("remover"), Token);
            await CommitAsync(services);
        });

        Assert.Empty(await FactorIdsAsync(account));
        Assert.Equal(["0"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.factor_codes where factor_id = @f", ("f", Guid.Parse(factor))));
        Assert.Null(await RemainingAsync(module, account));
        Assert.Equal(["remover"], await database.ReadAsSuperuserAsync("select updated_by from identity.accounts where id = @id", ("id", account)));
    }

    /// <summary>Replacing or removing the factor of an account that has none throws, and nothing is written.</summary>
    [Fact]
    public async Task ReplacingOrRemovingWithoutAFactorThrowsAndWritesNothing()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(database, NewEmail());

        await Assert.ThrowsAsync<InvalidOperationException>(() => module.InUnitOfWorkAsync(async services =>
        {
            await Factors(services).ReplaceAsync(new(account), At, new("someone"), Token);
            await CommitAsync(services);
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => module.InUnitOfWorkAsync(async services =>
        {
            await Factors(services).RemoveAsync(new(account), At, new("someone"), Token);
            await CommitAsync(services);
        }));

        Assert.Empty(await FactorIdsAsync(account));
        Assert.Equal([string.Empty], await database.ReadAsSuperuserAsync("select coalesce(updated_by, '') from identity.accounts where id = @id", ("id", account)));
    }

    /// <summary>
    /// Voiding the proofs (#280) deletes the account's unused proofs of every session, keeps its used ones, one marked
    /// used in the same unit of work included, and another account's.
    /// </summary>
    [Fact]
    public async Task VoidingTheProofsDeletesTheUnusedOnesOfTheAccountOnly()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (account, other) = (await SeedAsync(database, NewEmail()), await SeedAsync(database, NewEmail()));
        var unused = Grant(account, Guid.NewGuid(), FactorOperation.AddContact);
        var otherSession = Grant(account, Guid.NewGuid(), FactorOperation.RemoveFactor);
        var usedBefore = Grant(account, Guid.NewGuid(), FactorOperation.ReplaceFactor);
        var usedNow = Grant(account, Guid.NewGuid(), FactorOperation.RemoveFactor);
        var others = Grant(other, Guid.NewGuid(), FactorOperation.RemoveFactor);
        await module.InUnitOfWorkAsync(async services =>
        {
            foreach (var proof in new[] { unused, otherSession, usedBefore, usedNow, others })
                await Factors(services).AddProofAsync(proof, Token);
            await CommitAsync(services);
        });
        await module.InUnitOfWorkAsync(async services =>
        {
            usedBefore.Use(At.AddMinutes(1));
            await Factors(services).UsedAsync(usedBefore, Token);
            await CommitAsync(services);
        });

        await module.InUnitOfWorkAsync(async services =>
        {
            usedNow.Use(At.AddMinutes(2));
            await Factors(services).UsedAsync(usedNow, Token);
            await Factors(services).VoidProofsAsync(new(account), Token);
            await CommitAsync(services);
        });

        Assert.Equal(
            new[] { usedBefore.Id.Value.ToString(), usedNow.Id.Value.ToString() }.Order(StringComparer.Ordinal),
            await database.ReadAsSuperuserAsync("select id::text from identity.factor_proofs where account_id = @id order by 1", ("id", account)));
        Assert.Equal(
            [others.Id.Value.ToString()],
            await database.ReadAsSuperuserAsync("select id::text from identity.factor_proofs where account_id = @id and used_at is null", ("id", other)));
    }

    private static FactorProof Grant(Guid account, Guid session, FactorOperation operation) =>
        FactorProof.Grant(new(account), session, operation, null, At);

    private static SaasBtp.Identity.Features.Ports.IFactorStore Factors(IServiceProvider services) =>
        services.GetRequiredService<SaasBtp.Identity.Features.Ports.IFactorStore>();

    private static Task<bool> RedeemAsync(ModuleServices module, Guid account, string code) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var redeemed = await Factors(services).RedeemAsync(new(account), code, At.AddHours(2), Token);
            await CommitAsync(services);
            return redeemed;
        });

    private Task<List<string>> FactorIdsAsync(Guid account) =>
        database.ReadAsSuperuserAsync("select id::text from identity.factors where account_id = @id", ("id", account));

    private Task<List<string>> HashesAsync(Guid account) =>
        database.ReadAsSuperuserAsync(
            "select c.hash from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id", ("id", account));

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
