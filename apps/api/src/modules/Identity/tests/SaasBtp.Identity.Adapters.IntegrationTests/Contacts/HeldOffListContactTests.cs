using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Factor.Prove;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Contacts;

/// <summary>
/// A phone number an account holds whose country has left the destination list (#470; ADR-ARCH-052 decision 1,
/// <c>ContactReader.ReadHeld</c>): the module on the migrated database with the list "+225" only, the staging list
/// without "+33", and an account holding a French mobile number recorded while "+33" was on it. The number is removed or
/// changed as any held contact, with its code or a factor proof, the proof obtained now; a French number the account
/// does not hold is answered as before, the pending recovery's 409 included; a French number given to be used is
/// still refused.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed class HeldOffListContactTests(IdentityDatabase database)
{
    /// <summary>A well-formed code no challenge issued.</summary>
    private const string WrongCode = "00000000";

    private readonly Contact French = NewFrancePhone();

    private readonly Contact E1 = NewAddress();

    private readonly Contact P1 = NewPhone();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Done when 1: the held French number is removed with the code a request recorded before "+33" left the list.</summary>
    [Fact]
    public async Task AHeldNumberOffTheListIsRemovedWithItsCode()
    {
        await using var test = await Test.StartAsync(database, French, E1);
        var code = await test.CodeAsync(French);

        Assert.IsType<RemoveContactOutcome.Removed>(await test.RemoveAsync(French.Value, code));

        Assert.Equal([E1.NormalizedValue], await test.Bench.Notices.HeldAsync(test.Account));
        Assert.Equal(["true"], await CodeUsedAsync(French));
        Assert.Equal(Told("contact_removed", French, E1), await test.Bench.ToldAsync(test.Account));
    }

    /// <summary>
    /// Done when 1: a proof of the factor for removing the held French number is obtained now, with the list as it is,
    /// and removes it, used once.
    /// </summary>
    [Fact]
    public async Task AHeldNumberOffTheListIsRemovedWithAProofObtainedNow()
    {
        await using var test = await Test.StartAsync(database, French, E1);
        var codes = await test.RegisterFactorAsync();

        Assert.IsType<ProveFactorOutcome.Proved>(await test.ProveAsync("removeContact", French.Value, codes[0]));
        Assert.IsType<RemoveContactOutcome.Removed>(await test.RemoveAsync(French.Value, null));

        Assert.Equal([E1.NormalizedValue], await test.Bench.Notices.HeldAsync(test.Account));
        Assert.Equal(["true"], await database.ReadAsSuperuserAsync(
            "select bool_and(used_at is not null)::text from identity.factor_proofs where account_id = @id", ("id", test.Account.Value)));
    }

    /// <summary>Done when 2: the held French number is replaced by a change with both codes.</summary>
    [Fact]
    public async Task AHeldNumberOffTheListIsReplacedWithItsCode()
    {
        await using var test = await Test.StartAsync(database, French, E1);
        var (former, added) = (await test.CodeAsync(French), await test.CodeAsync(P1));

        Assert.IsType<ChangeContactOutcome.Changed>(await test.ChangeAsync(French.Value, former, P1.Value, added));

        Assert.Equal(Sorted(E1, P1), await test.Bench.Notices.HeldAsync(test.Account));
        Assert.Equal(["true"], await CodeUsedAsync(French));
        Assert.Equal(Told("contact_changed", French, E1), await test.Bench.ToldAsync(test.Account));
    }

    /// <summary>Done when 2: an account with a factor replaces the held French number with a proof on the new number, no former code.</summary>
    [Fact]
    public async Task AHeldNumberOffTheListIsReplacedWithAProof()
    {
        await using var test = await Test.StartAsync(database, French, E1);
        var codes = await test.RegisterFactorAsync();
        var added = await test.CodeAsync(P1);

        Assert.IsType<ProveFactorOutcome.Proved>(await test.ProveAsync("changeContact", P1.Value, codes[0]));
        Assert.IsType<ChangeContactOutcome.Changed>(await test.ChangeAsync(French.Value, null, P1.Value, added));

        Assert.Equal(Sorted(E1, P1), await test.Bench.Notices.HeldAsync(test.Account));
    }

    /// <summary>
    /// Done when 3: a French number the account does not hold is answered as before, 422 on its field, with a code, a
    /// wrong code or none, and while a recovery of the account is pending: no challenge held for it, no code or factor
    /// failure counted, nothing written.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANumberOffTheListTheAccountDoesNotHoldIsAnsweredAsBefore(bool recoveryPending)
    {
        await using var test = await Test.StartAsync(database, P1, E1);
        var codes = await test.RegisterFactorAsync();
        var other = NewFrancePhone();
        if (recoveryPending)
            await test.Bench.AskAsync(test.Account, [P1], null, E1);
        var before = await test.Bench.RowsOfAsync(test.Account);

        Assert.Equal(new RemoveContactOutcome.Unusable(true, false), await test.RemoveAsync(other.Value, WrongCode));
        Assert.Equal(new RemoveContactOutcome.Unusable(true, false), await test.RemoveAsync(other.Value, null));
        var change = Assert.IsType<ChangeContactOutcome.Unusable>(await test.ChangeAsync(other.Value, WrongCode, NewPhone().Value, WrongCode));
        Assert.Equal(["former.contact"], change.ContactFields);
        Assert.Empty(change.CodeFields);
        var proof = Assert.IsType<ProveFactorOutcome.Unusable>(await test.ProveAsync("removeContact", other.Value, codes[0]));
        Assert.Equal([ProveFactorHandler.TargetField], proof.Fields);

        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select id::text from identity.code_challenges where normalized_value = @value", ("value", other.NormalizedValue)));
        Assert.Equal(["0"], await database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.factor_failures where account_id = @id", ("id", test.Account.Value)));
        Assert.Equal(before, await test.Bench.RowsOfAsync(test.Account));
    }

    /// <summary>
    /// The refusal of a French number the account does not hold is read in the unit of work: a session ended meanwhile
    /// outranks it, as every refusal of a signed-in operation (ADR-ARCH-057 decision 4), and nothing is answered.
    /// </summary>
    [Fact]
    public async Task AnEndedSessionOutranksTheRefusalOfANumberOffTheListTheAccountDoesNotHold()
    {
        await using var test = await Test.StartAsync(database, P1, E1);
        var codes = await test.RegisterFactorAsync();
        var other = NewFrancePhone();
        await IdentityDatabase.ExecuteAsync(
            database.Superuser, "update identity.authorizations set status = 'revoked' where id = @id", ("id", test.Session.Authorization));

        Assert.Null(await test.RemoveAsync(other.Value, WrongCode));
        Assert.Null(await test.ChangeAsync(other.Value, WrongCode, NewPhone().Value, WrongCode));
        Assert.Null(await test.ProveAsync("removeContact", other.Value, codes[0]));
    }

    /// <summary>
    /// The holding read again under the account's row: a held French number removed by another request between the
    /// reading with no lock and the row is answered 422 on its field, as one the account does not hold, whatever its
    /// code or proof, and the failure of a wrong code is not kept.
    /// </summary>
    [Theory]
    [InlineData("remove with a wrong code")]
    [InlineData("remove without a code")]
    [InlineData("change with a wrong former code")]
    public async Task ANumberOffTheListRemovedMeanwhileIsAnsweredAsNotHeld(string request)
    {
        await using var test = await Test.StartAsync(database, French, E1, P1);
        await test.CodeAsync(French);

        Task<object?> answer;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", test.Account.Value));
            await held.ExecuteAsync(
                "delete from identity.contacts where account_id = @id and normalized_value = @value",
                ("id", test.Account.Value), ("value", French.NormalizedValue));
            answer = request switch
            {
                "remove with a wrong code" => Boxed(test.RemoveAsync(French.Value, WrongCode)),
                "remove without a code" => Boxed(test.RemoveAsync(French.Value, null)),
                _ => Boxed(test.ChangeAsync(French.Value, WrongCode, NewPhone().Value, WrongCode)),
            };
            await test.Bench.WaitingOnALockAsync("transactionid");
            await held.CommitAsync();
        }

        var outcome = await answer.WaitAsync(Patience, Token);
        if (outcome is ChangeContactOutcome.Unusable change)
        {
            Assert.Equal(["former.contact"], change.ContactFields);
            Assert.Empty(change.CodeFields);
        }
        else
        {
            Assert.Equal(new RemoveContactOutcome.Unusable(true, false), outcome);
        }

        Assert.Equal(["0"], await database.ReadAsSuperuserAsync(
            "select consecutive_failures::text from identity.code_challenges where normalized_value = @value", ("value", French.NormalizedValue)));
        Assert.Equal(Sorted(E1, P1), await test.Bench.Notices.HeldAsync(test.Account));

        static async Task<object?> Boxed<T>(Task<T> task) => await task;
    }

    /// <summary>Done when 4: a French number given to be used is refused as before, as a change's new contact and as a proof's new target.</summary>
    [Fact]
    public async Task ANumberOffTheListIsStillRefusedAsANewContact()
    {
        await using var test = await Test.StartAsync(database, French, E1, P1);
        var codes = await test.RegisterFactorAsync();
        var other = NewFrancePhone();

        // Held or not, a French number is no new contact.
        foreach (var replacement in new[] { other, French })
        {
            var change = Assert.IsType<ChangeContactOutcome.Unusable>(await test.ChangeAsync(E1.Value, WrongCode, replacement.Value, WrongCode));
            Assert.Equal(["new.contact"], change.ContactFields);
        }

        foreach (var operation in new[] { "addContact", "changeContact" })
        {
            var proof = Assert.IsType<ProveFactorOutcome.Unusable>(await test.ProveAsync(operation, other.Value, codes[0]));
            Assert.Equal([ProveFactorHandler.TargetField], proof.Fields);
        }
    }

    /// <summary>The pending recovery's 409 is unchanged for a contact on the list.</summary>
    [Fact]
    public async Task AContactOnTheListIsStillRefusedWhileARecoveryIsPending()
    {
        await using var test = await Test.StartAsync(database, P1, E1, French);
        await test.Bench.AskAsync(test.Account, [P1], null, E1);

        Assert.IsType<RemoveContactOutcome.RecoveryPending>(await test.RemoveAsync(P1.Value, WrongCode));
        Assert.IsType<RemoveContactOutcome.RecoveryPending>(await test.RemoveAsync(French.Value, WrongCode));
    }

    private Task<List<string>> CodeUsedAsync(Contact contact) =>
        database.ReadAsSuperuserAsync(
            "select live_used::text from identity.code_challenges where normalized_value = @value", ("value", contact.NormalizedValue));

    private static List<string> Sorted(params Contact[] contacts) =>
        [.. contacts.Select(contact => contact.NormalizedValue).Order(StringComparer.Ordinal)];

    private static List<string> Told(string kind, params Contact[] contacts) =>
        [.. contacts.Select(contact => $"{kind}|{contact.NormalizedValue}").Order(StringComparer.Ordinal)];

    /// <summary>The bench with the list "+225" only, an account holding the contacts given, and a session of it, signed in with its last contact, as the caller.</summary>
    private sealed class Test : IAsyncDisposable
    {
        private Test(EffectBench bench, AccountId account, SeededSession session)
        {
            Bench = bench;
            Account = account;
            Session = session;
        }

        public EffectBench Bench { get; }

        public AccountId Account { get; }

        public SeededSession Session { get; }

        public static async Task<Test> StartAsync(IdentityDatabase database, params Contact[] held)
        {
            var caller = new NamedCaller();
            var bench = await EffectBench.StartAsync(
                database,
                services => services.AddSingleton<ICaller>(caller),
                settings => settings["Contacts:Destinations:1"] = null);
            try
            {
                var account = await bench.Notices.SeedAccountAsync(held);
                var session = await bench.SessionAsync(account, held[^1]);
                caller.Person = new SignedInPerson(account, session.Authorization);
                return new Test(bench, account, session);
            }
            catch
            {
                await bench.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// Records a code for <paramref name="contact"/> now, as a request recorded it while its country was on the list:
        /// its challenge held for the contact as <see cref="NoticeBench.Reader"/>, whose list holds "+33", reads it.
        /// </summary>
        public Task<string> CodeAsync(Contact contact) =>
            CommitAsync(async services =>
            {
                var challenge = await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(contact, Token);
                return Assert.IsType<IssueCodeOutcome.Sent>(services.GetRequiredService<IssueCodeHandler>().Handle(challenge)).Code.Value;
            });

        /// <summary>Registers the account's stronger factor and returns its codes.</summary>
        public async Task<IReadOnlyList<string>> RegisterFactorAsync() =>
            await CommitAsync(services => services.GetRequiredService<IFactorStore>()
                .RegisterAsync(Account, Bench.Clock.GetUtcNow(), new Actor(Account.Value.ToString("D")), Token));

        public async Task<RemoveContactOutcome?> RemoveAsync(string contact, string? code)
        {
            await using var scope = Bench.Notices.Module.Scope();
            return await scope.ServiceProvider.GetRequiredService<RemoveContactHandler>().RemoveAsync(contact, code, Token, Token);
        }

        public async Task<ChangeContactOutcome?> ChangeAsync(string former, string? formerCode, string replacement, string? replacementCode)
        {
            await using var scope = Bench.Notices.Module.Scope();
            return await scope.ServiceProvider.GetRequiredService<ChangeContactHandler>()
                .ChangeAsync(former, formerCode, replacement, replacementCode, Token, Token);
        }

        public async Task<ProveFactorOutcome?> ProveAsync(string operation, string target, string code)
        {
            await using var scope = Bench.Notices.Module.Scope();
            return await scope.ServiceProvider.GetRequiredService<ProveFactorHandler>().ProveAsync(operation, target, code, Token);
        }

        public ValueTask DisposeAsync() => Bench.DisposeAsync();

        private Task<T> CommitAsync<T>(Func<IServiceProvider, Task<T>> operation) =>
            Bench.Notices.Module.InUnitOfWorkAsync(async services =>
            {
                var result = await operation(services);
                await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
                return result;
            });
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller : ICaller
    {
        public SignedInPerson? Person { get; set; }

        public SignedInPerson? Current => Person;
    }
}
