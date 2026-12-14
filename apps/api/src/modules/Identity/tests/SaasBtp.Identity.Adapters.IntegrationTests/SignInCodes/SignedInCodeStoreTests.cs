using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.Limits;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Limits.DailyCountsHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignInCodes;

/// <summary>
/// The units of work of a signed-in code request (#276) on PostgreSQL: the check before Siteverify decides
/// nothing and is rolled back; the recording takes a per-IP permit only for a held contact, or for an
/// unheld one with a token it accepts now; a refusal deletes the challenge row the recording created, and
/// keeps one that was there before.
/// </summary>
[Collection(DailyCountsTable.Name)]
public sealed class SignedInCodeStoreTests(IdentityDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.5");

    /// <summary>The check answers held, not held and ended, and leaves no challenge row and no lock behind it.</summary>
    [Fact]
    public async Task TheCheckAnswersAndWritesNothing()
    {
        var limit = new CountingLimit();
        await using var module = Start(limit);
        var (person, phone) = await SignedInAsync();
        var email = SignInRows.NewEmail();

        Assert.Equal(ContactCheck.Held, await InScopeAsync(module, (store, read) => store.CheckAsync(person, read(phone), Token)));
        Assert.Equal(ContactCheck.NotHeld, await InScopeAsync(module, (store, read) => store.CheckAsync(person, read(email), Token)));
        await EndAsync(person);
        Assert.Equal(ContactCheck.SessionEnded, await InScopeAsync(module, (store, read) => store.CheckAsync(person, read(email), Token)));

        Assert.Empty(await ChallengesAsync(phone));
        Assert.Empty(await ChallengesAsync(email));
        Assert.Equal(0, limit.Asked);
    }

    /// <summary>
    /// An unheld contact without a token, or with a token accepted before, is refused before the per-IP
    /// limit: no permit asked, no challenge row, nothing counted.
    /// </summary>
    [Fact]
    public async Task ANewContactWithoutATokenAcceptedNowTakesNoPermit()
    {
        var limit = new CountingLimit();
        await using var module = Start(limit);
        var (person, _) = await SignedInAsync();
        var token = $"token-{Guid.NewGuid():N}";
        Assert.IsType<SignedInRecording.Recorded>(await RecordAsync(module, person, SignInRows.NewEmail(), token));
        Assert.Equal(1, limit.Asked);
        var email = SignInRows.NewEmail();

        foreach (var passed in new[] { null, token })
            Assert.Same(SignedInRecording.CheckFailed.Instance, await RecordAsync(module, person, email, passed));

        Assert.Equal(1, limit.Asked);
        Assert.Empty(await ChallengesAsync(email));
    }

    /// <summary>A held contact takes a permit without a token; a token sent with it is neither accepted nor stored.</summary>
    [Fact]
    public async Task AHeldContactTakesAPermitAndItsTokenLeavesNoRow()
    {
        var limit = new CountingLimit();
        await using var module = Start(limit);
        var (person, phone) = await SignedInAsync();
        var token = $"token-{Guid.NewGuid():N}";

        Assert.IsType<SignedInRecording.Recorded>(await RecordAsync(module, person, phone, token));

        Assert.Equal(1, limit.Asked);
        Assert.Empty(await TokenRowsAsync(token));
    }

    /// <summary>
    /// A per-IP refusal deletes the challenge row the recording inserted and commits the token's acceptance;
    /// a row that was there before stays.
    /// </summary>
    [Fact]
    public async Task APerIpRefusalDeletesOnlyTheRowItCreatedAndCommitsTheToken()
    {
        var limit = new CountingLimit { Refuse = true };
        await using var module = Start(limit);
        var (person, _) = await SignedInAsync();
        var (fresh, token) = (SignInRows.NewEmail(), $"token-{Guid.NewGuid():N}");

        Assert.IsType<SignedInRecording.Refused>(await RecordAsync(module, person, fresh, token));

        Assert.Empty(await ChallengesAsync(fresh));
        Assert.Single(await TokenRowsAsync(token));

        var existing = SignInRows.NewEmail();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.code_challenges (id, normalized_value, replaced_codes, consecutive_failures, aggregate_version)
            values (@id, @v, '[]'::jsonb, 0, 1)
            """,
            ("id", Guid.CreateVersion7()),
            ("v", existing.ToUpperInvariant()));
        var row = await ChallengesAsync(existing);

        Assert.IsType<SignedInRecording.Refused>(await RecordAsync(module, person, existing, $"token-{Guid.NewGuid():N}"));

        Assert.Equal(row, await ChallengesAsync(existing));
    }

    /// <summary>
    /// A new contact only (#319, ADR-ARCH-073): a contact the account holds when the recording reads it, as one
    /// acquired after the check, is refused as a failed check, rolled back before the permit: no permit, no
    /// challenge row written, the token not accepted. The same option records a contact the account does not hold.
    /// </summary>
    [Fact]
    public async Task ANewContactOnlyRecordingRefusesAContactTheAccountHoldsBeforeAnyPermit()
    {
        var limit = new CountingLimit();
        await using var module = Start(limit);
        var (person, phone) = await SignedInAsync();
        var token = $"token-{Guid.NewGuid():N}";
        var challenges = await ChallengesAsync(phone);

        Assert.Same(SignedInRecording.CheckFailed.Instance, await RecordAsync(module, person, phone, token, newContactOnly: true));

        Assert.Equal(0, limit.Asked);
        Assert.Equal(challenges, await ChallengesAsync(phone));
        Assert.Empty(await TokenRowsAsync(token));

        Assert.IsType<SignedInRecording.Recorded>(await RecordAsync(module, person, SignInRows.NewEmail(), token, newContactOnly: true));
        Assert.Equal(1, limit.Asked);
    }

    /// <summary>An ended session answers null, the recording's 401: no permit, no row, the token not accepted.</summary>
    [Fact]
    public async Task AnEndedSessionRecordsNothing()
    {
        var limit = new CountingLimit();
        await using var module = Start(limit);
        var (person, _) = await SignedInAsync();
        await EndAsync(person);
        var (email, token) = (SignInRows.NewEmail(), $"token-{Guid.NewGuid():N}");

        Assert.Null(await RecordAsync(module, person, email, token));

        Assert.Equal(0, limit.Asked);
        Assert.Empty(await ChallengesAsync(email));
        Assert.Empty(await TokenRowsAsync(token));
    }

    private ModuleServices Start(CountingLimit limit) =>
        Module(
            database.Identity,
            new FakeTimeProvider(DateTimeOffset.UtcNow),
            configure: services =>
            {
                services.RemoveAll<IClientAddressLimit>();
                services.AddSingleton<IClientAddressLimit>(limit);
            });

    private async Task<(SignedInPerson Person, string Phone)> SignedInAsync()
    {
        var phone = SignInRows.NewPhone();
        var account = await SignInRows.SeedPhoneAsync(database, phone);
        var session = await Authorizations.InsertAsync(database, account, "valid");
        return (new SignedInPerson(new AccountId(account), session), phone);
    }

    private Task<int> EndAsync(SignedInPerson person) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            "update identity.authorizations set status = 'revoked' where id = @id",
            ("id", person.Session));

    private static Task<SignedInRecording?> RecordAsync(
        ModuleServices module, SignedInPerson person, string writing, string? token, bool newContactOnly = false) =>
        InScopeAsync(module, (store, read) => store.RecordAsync(person, read(writing), token, Client, newContactOnly, Token));

    /// <summary>Calls the store from a request's scope, as the handler does; the store opens its own units of work.</summary>
    private static async Task<T> InScopeAsync<T>(ModuleServices module, Func<ISignedInCodeStore, Func<string, Contact>, Task<T>> call)
    {
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;
        var reader = services.GetRequiredService<ContactReader>();
        return await call(services.GetRequiredService<ISignedInCodeStore>(), writing => reader.Read(writing).Value);
    }

    private Task<List<string>> ChallengesAsync(string writing) =>
        database.ReadAsSuperuserAsync(
            "select id::text from identity.code_challenges where normalized_value = @v",
            ("v", writing.Contains('@', StringComparison.Ordinal) ? writing.ToUpperInvariant() : writing));

    private Task<List<string>> TokenRowsAsync(string token) =>
        database.ReadAsSuperuserAsync(
            "select accepted_at::text from identity.turnstile_tokens where token_hash = @hash",
            ("hash", System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))));

    /// <summary>The per-IP limit, counting what it is asked; it refuses while <see cref="Refuse"/> is set.</summary>
    private sealed class CountingLimit : IClientAddressLimit
    {
        private int _asked;

        public bool Refuse { get; init; }

        public int Asked => Volatile.Read(ref _asked);

        public AddressPermit TryAcquire(IPAddress? client)
        {
            Interlocked.Increment(ref _asked);
            return Refuse ? new AddressPermit.Refused(DateTimeOffset.UtcNow.AddHours(1)) : AddressPermit.Granted.Instance;
        }
    }
}
