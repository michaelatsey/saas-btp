using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Persistence.Factors;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Factors;

/// <summary>
/// Proving the stronger factor on the migrated database (ADR-ARCH-047 decision 3; ADR-ARCH-048 decisions 1 and 6;
/// BP002-AC-21, BP002-AC-35; INV-ACCESS-11 level 2; #279): Identity's redemption over the factor's store, the failed
/// proofs per session and per contact, Identity's lockout on the factor's own options, and the proofs' rows.
/// </summary>
public sealed class FactorProofStoreTests(IdentityDatabase database)
{
    /// <summary>Now, to the microsecond PostgreSQL keeps.</summary>
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A code redeemed is used once: its hash kept, its use stamped, the same code refused afterwards.</summary>
    [Fact]
    public async Task INV_ACCESS_11_ACodeIsUsedOnceAndRefusedAfterwards()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (account, codes) = await AccountWithFactorAsync(module);
        var hashes = await HashesAsync(account);

        Assert.True(await RedeemAsync(module, account, codes[3]));
        Assert.False(await RedeemAsync(module, account, codes[3]));
        Assert.False(await RedeemAsync(module, account, "000000000000"));

        Assert.Equal(hashes, await HashesAsync(account));
        Assert.Equal(["1"], await database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id and c.used_at is not null",
            ("id", account.Value)));
        Assert.Equal(9, await module.InUnitOfWorkAsync(services => Factors(services).RemainingAsync(account, Token)));
    }

    /// <summary>A proof's row: written with its session, operation and target, read back for that session only, used once.</summary>
    [Fact]
    public async Task BP002_AC_35_AProofIsReadForItsSessionAndOperationAndUsedOnce()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (account, _) = await AccountWithFactorAsync(module);
        var (session, other) = (Guid.NewGuid(), Guid.NewGuid());
        var target = await module.InUnitOfWorkAsync(services => Task.FromResult(Read(services, NewEmail())));
        var granted = FactorProof.Grant(account, session, FactorOperation.AddContact, target, At);
        await CommitAsync(module, services => Factors(services).AddProofAsync(granted, Token));

        var read = Assert.Single(await ProofsAsync(module, account, session, FactorOperation.AddContact));
        Assert.Equal((granted.Id, granted.Target, granted.ProvedAt), (read.Id, read.Target, read.ProvedAt));
        Assert.Empty(await ProofsAsync(module, account, other, FactorOperation.AddContact));
        Assert.Empty(await ProofsAsync(module, account, session, FactorOperation.RemoveContact));

        await CommitAsync(module, async services =>
        {
            var proof = Assert.Single(await Factors(services).ProofsAsync(account, session, FactorOperation.AddContact, Token));
            proof.Use(At.AddMinutes(1));
            await Factors(services).UsedAsync(proof, Token);
        });

        var used = Assert.Single(await ProofsAsync(module, account, session, FactorOperation.AddContact));
        Assert.False(used.Serves(session, FactorOperation.AddContact, target, At.AddMinutes(1)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CommitAsync(module, async services =>
        {
            var proof = FactorProof.Restore(granted.Id, account, session, FactorOperation.AddContact, granted.Target, granted.ProvedAt, null);
            proof.Use(At.AddMinutes(2));
            await Factors(services).UsedAsync(proof, Token);
        }));
    }

    /// <summary>
    /// The failures: 5 of one session retire it; 5 more of a second session of the same contact retire that one and
    /// lock the contact 24 hours from the 10th; the other contact is not locked; every failure counted by Identity.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_FailuresArePersistedPerSessionAndPerContactAndCountedAcrossTheAccount()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (account, _) = await AccountWithFactorAsync(module);
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        const string P1 = "+2250747318432";
        const string E1 = "AWA@EXAMPLE.CI";

        FactorLockState state = null!;
        for (var i = 0; i < 5; i++)
            state = await FailAsync(module, account, first, P1, At.AddMinutes(i));
        Assert.Equal(5, state.SessionFailures);
        Assert.IsType<FactorLock.Retired>(state.At(At.AddMinutes(5)));
        Assert.Equal(0, (await StateAsync(module, account, second, P1, At.AddMinutes(5))).SessionFailures);

        for (var i = 5; i < 10; i++)
            state = await FailAsync(module, account, second, P1, At.AddMinutes(i));
        var lockedUntil = At.AddMinutes(9) + FactorLocks.ContactLockDuration;
        Assert.Equal(lockedUntil, state.ContactLockedUntil);

        var third = await StateAsync(module, account, Guid.NewGuid(), P1, At.AddMinutes(10));
        Assert.Equal(lockedUntil, Assert.IsType<FactorLock.Locked>(third.At(At.AddMinutes(10))).RetryAt);
        Assert.IsType<FactorLock.Open>((await StateAsync(module, account, Guid.NewGuid(), E1, At.AddMinutes(10))).At(At.AddMinutes(10)));
        Assert.Equal(["10"], await AccountColumnAsync(account, "access_failed_count::text"));
        Assert.Equal(["10"], await database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.factor_failures where account_id = @id", ("id", account.Value)));
    }

    /// <summary>A failure more than 24 hours after the others does not reach the contact's 10.</summary>
    [Fact]
    public async Task BP002_AC_21_OnlyTheFailuresWithinTwentyFourHoursCountTowardsTheContactsLock()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (account, _) = await AccountWithFactorAsync(module);
        for (var i = 0; i < 9; i++)
            await FailAsync(module, account, Guid.NewGuid(), "AWA@EXAMPLE.CI", At.AddMinutes(i));

        var state = await FailAsync(module, account, Guid.NewGuid(), "AWA@EXAMPLE.CI", At + FactorLocks.ContactWindow);

        Assert.Null(state.ContactLockedUntil);
    }

    /// <summary>
    /// The account tier, on an account created through the account repository: Identity's lockout enabled on it; its
    /// 100th consecutive failure locks it 15 minutes through the factor's manager; a correct code returns the count
    /// to zero; and the container's Identity options, which every other user of Identity reads, keep their lockout.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_TheHundredthConsecutiveFailureLocksTheAccountThroughIdentitysLockoutOnTheFactorOnly()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await module.InUnitOfWorkAsync(async services =>
        {
            var created = Account.Create(Read(services, NewEmail()), new Actor("factor-proof-tests"), new FakeTimeProvider(At));
            await services.GetRequiredService<IAccountRepository>().AddAsync(created, Token);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return created.Id;
        });
        var codes = await RegisterAsync(module, account);
        Assert.Equal(["true"], await AccountColumnAsync(account, "lockout_enabled::text"));

        await SetAccessFailedCountAsync(account, 98);
        var before = await FailAsync(module, account, Guid.NewGuid(), "C", At);
        Assert.Null(before.AccountLockedUntil);

        var locked = await FailAsync(module, account, Guid.NewGuid(), "C", At);
        var until = Assert.IsType<FactorLock.Locked>(locked.At(At)).RetryAt;
        Assert.InRange(until - At, FactorLocks.AccountLockDuration - TimeSpan.FromMinutes(1), FactorLocks.AccountLockDuration + TimeSpan.FromSeconds(1));
        Assert.Equal(["0|true"], await AccountColumnAsync(account, "access_failed_count::text || '|' || (lockout_end > now() + interval '14 minutes')::text"));

        await module.InUnitOfWorkAsync(async services =>
        {
            Assert.Equal(new LockoutOptions().MaxFailedAccessAttempts, services.GetRequiredService<IOptions<IdentityOptions>>().Value.Lockout.MaxFailedAccessAttempts);
            Assert.Equal(new LockoutOptions().DefaultLockoutTimeSpan, services.GetRequiredService<IOptions<IdentityOptions>>().Value.Lockout.DefaultLockoutTimeSpan);
            var manager = services.GetRequiredService<FactorCodeManager>();
            Assert.Equal(FactorLocks.AccountFailures, manager.Options.Lockout.MaxFailedAccessAttempts);
            Assert.Equal(FactorLocks.AccountLockDuration, manager.Options.Lockout.DefaultLockoutTimeSpan);
        });

        await SetAccessFailedCountAsync(account, 42);
        await IdentityDatabase.ExecuteAsync(database.Superuser, "update identity.accounts set lockout_end = null where id = @id", ("id", account.Value));
        Assert.True(await RedeemAsync(module, account, codes[0]));
        Assert.Equal(["0"], await AccountColumnAsync(account, "access_failed_count::text"));
    }

    private static IFactorStore Factors(IServiceProvider services) => services.GetRequiredService<IFactorStore>();

    private static Contact Read(IServiceProvider services, string writing) => services.GetRequiredService<ContactReader>().Read(writing).Value;

    private static async Task CommitAsync(ModuleServices module, Func<IServiceProvider, Task> operation) =>
        await module.InUnitOfWorkAsync(async services =>
        {
            await operation(services);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
        });

    private async Task<(AccountId Account, List<string> Codes)> AccountWithFactorAsync(ModuleServices module)
    {
        var account = new AccountId(await SeedAsync(database, NewEmail()));
        return (account, await RegisterAsync(module, account));
    }

    private static Task<List<string>> RegisterAsync(ModuleServices module, AccountId account) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var codes = (await Factors(services).RegisterAsync(account, At, new("someone"), Token)).ToList();
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return codes;
        });

    private static Task<bool> RedeemAsync(ModuleServices module, AccountId account, string code) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var redeemed = await Factors(services).RedeemAsync(account, code, At, Token);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return redeemed;
        });

    private static Task<FactorLockState> FailAsync(ModuleServices module, AccountId account, Guid session, string contact, DateTimeOffset at) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var state = await Factors(services).RecordFailureAsync(account, session, contact, at, Token);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return state;
        });

    private static Task<FactorLockState> StateAsync(ModuleServices module, AccountId account, Guid session, string contact, DateTimeOffset now) =>
        module.InUnitOfWorkAsync(services => Factors(services).LockStateAsync(account, session, contact, now, Token));

    private static Task<IReadOnlyList<FactorProof>> ProofsAsync(ModuleServices module, AccountId account, Guid session, FactorOperation operation) =>
        module.InUnitOfWorkAsync(services => Factors(services).ProofsAsync(account, session, operation, Token));

    private Task<List<string>> HashesAsync(AccountId account) =>
        database.ReadAsSuperuserAsync(
            "select c.hash from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id order by c.id",
            ("id", account.Value));

    private Task<List<string>> AccountColumnAsync(AccountId account, string expression) =>
        database.ReadAsSuperuserAsync($"select {expression} from identity.accounts where id = @id", ("id", account.Value));

    private async Task SetAccessFailedCountAsync(AccountId account, int count) =>
        await IdentityDatabase.ExecuteAsync(database.Superuser, "update identity.accounts set access_failed_count = @count where id = @id", ("count", count), ("id", account.Value));
}
