using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The sign-in with a code on fake ports: one challenge a contact and one list of accounts, as a unit of
/// work of the identity host reads them, on one fake clock. A test asks for a code, enters it and reads
/// what the sign-in came to, and what it read of the accounts.
/// </summary>
internal sealed class SignInWithCodeBench
{
    /// <summary>P1, P2 and E1 of acceptance.md.</summary>
    public const string P1 = "+2250747318432";

    public const string P2 = "+2250747318433";

    public const string E1 = "awa@example.ci";

    public static readonly DateTimeOffset Start = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly ContactReader _reader = new(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant());

    public SignInWithCodeBench()
    {
        Issuer = new IssueCodeHandler(Clock, Hasher);
        Handler = new SignInWithCodeHandler(
            _reader, Challenges, new CodeTries(Tries, FakeClientAddress.Peer, new VerifyCodeHandler(Clock, Hasher)), Accounts, Accounts, Recoveries, Clock, Logs.CreateLogger<SignInWithCodeHandler>());
    }

    public FakeTimeProvider Clock { get; } = new(Start);

    /// <summary>The limit on code tries per client address the sign-in counts against (ADR-ARCH-076).</summary>
    public FakeCodeTryLimit Tries { get; } = new();

    public FakeCodeHasher Hasher { get; } = new();

    public CapturingLogs Logs { get; } = new();

    public FakeChallenges Challenges { get; } = new();

    public FakeAccounts Accounts { get; } = new();

    public FakeRecoveries Recoveries { get; } = new();

    public SignInWithCodeHandler Handler { get; }

    private IssueCodeHandler Issuer { get; }

    /// <summary>Reads <paramref name="text"/> as the module reads any contact.</summary>
    public Contact Read(string text) => _reader.Read(text).Value;

    /// <summary>An account holding these contacts, as one created earlier and stored.</summary>
    public Account Seed(params string[] contacts)
    {
        var account = Stored(AccountId.New(Start), [.. contacts.Select(Read)]);
        Accounts.Held.Add(account);
        return account;
    }

    /// <summary>The account <paramref name="id"/> rebuilt from storage, holding these contacts.</summary>
    public static Account Stored(AccountId id, params Contact[] contacts) =>
        Account.Restore(
            id, Start, MicroKit.Domain.ValueObjects.Common.Actor.Anonymous, null, null,
            contacts.Select(contact => new AccountContact(contact, Start)));

    /// <summary>Asks for a code for <paramref name="contact"/> now; the request must be accepted.</summary>
    public string Send(string contact) =>
        Assert.IsType<IssueCodeOutcome.Sent>(Issuer.Handle(Challenges.Of(Read(contact)))).Code.Value;

    public Task<SignInWithCodeOutcome> EnterAsync(string? contact, string? code, CreationAnswer answer = CreationAnswer.None) =>
        Handler.HandleAsync(contact, code, answer, TestContext.Current.CancellationToken);

    /// <summary>Enters <paramref name="code"/> under a flow issued for the code sent at <paramref name="issuedAt"/> (#318).</summary>
    public Task<SignInWithCodeOutcome> EnterIssuedAsync(string contact, string code, DateTimeOffset issuedAt, CreationAnswer answer = CreationAnswer.None) =>
        Handler.HandleAsync(contact, code, answer, issuedAt, TestContext.Current.CancellationToken);

    /// <summary>Enters wrong codes until the contact is locked, and returns the answers.</summary>
    public async Task<List<SignInWithCodeOutcome>> LockAsync(string contact, string code)
    {
        var answers = new List<SignInWithCodeOutcome>();
        for (var i = 0; i < CodeChallenge.FailuresPerLock; i++)
            answers.Add(await EnterAsync(contact, Bench.Other(code)));
        return answers;
    }
}

/// <summary>The challenges' repository: one challenge a normalized contact, held by counting the holds.</summary>
internal sealed class FakeChallenges : ICodeChallengeRepository
{
    private readonly Dictionary<string, CodeChallenge> _challenges = new(StringComparer.Ordinal);

    public int Holds { get; private set; }

    public CodeChallenge Of(Contact contact)
    {
        if (!_challenges.TryGetValue(contact.NormalizedValue, out var challenge))
            _challenges.Add(contact.NormalizedValue, challenge = CodeChallenge.Open(contact, SignInWithCodeBench.Start));
        return challenge;
    }

    public ValueTask<CodeChallenge> HoldAsync(Contact contact, CancellationToken cancellationToken = default)
    {
        Holds++;
        return ValueTask.FromResult(Of(contact));
    }

    public ValueTask<bool> ForgetCreatedAsync(CodeChallenge challenge, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}

/// <summary>The accounts' repository, and the store a sign-in settles on one with: every call it received is recorded, in order.</summary>
internal sealed class FakeAccounts : IAccountRepository, ISignInAccountStore
{
    public List<Account> Held { get; } = [];

    public List<Account> Added { get; } = [];

    public List<string> Calls { get; } = [];

    /// <summary>Runs as the lookup starts: a test moves the clock there.</summary>
    public Action? Finding { get; set; }

    /// <summary>Runs as the account's row is being locked: a test changes the accounts there, as another unit of work would have.</summary>
    public Action? Holding { get; set; }

    /// <summary>Runs as the account's row is held for update: a test advances the clock there, as a wait would.</summary>
    public Action? HoldingForChange { get; set; }

    public ValueTask<Account?> FindByContactAsync(Contact contact, CancellationToken cancellationToken = default)
    {
        Calls.Add("find");
        Finding?.Invoke();
        return ValueTask.FromResult(Held.Find(account => account.Contacts.Any(held => held.Contact.Equals(contact))));
    }

    public ValueTask<bool> HoldAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Calls.Add("hold");
        Holding?.Invoke();
        return ValueTask.FromResult(Held.Exists(held => held.Id == account));
    }

    public ValueTask<Account?> FindAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Calls.Add("find by id");
        return ValueTask.FromResult(Held.Find(held => held.Id == account));
    }

    public ValueTask<bool> HoldForChangeAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Calls.Add("hold for change");
        HoldingForChange?.Invoke();
        return ValueTask.FromResult(Held.Exists(held => held.Id == account));
    }

    public ValueTask AddAsync(Account account, CancellationToken cancellationToken = default)
    {
        Calls.Add("add");
        Added.Add(account);
        Held.Add(account);
        return ValueTask.CompletedTask;
    }

    /// <summary>Runs as the account created is being written: a test gives its contact to another account there, as an effect would have.</summary>
    public Action? Creating { get; set; }

    public async ValueTask<bool> TryCreateAsync(Account account, CancellationToken cancellationToken = default)
    {
        Creating?.Invoke();
        if (Held.Exists(held => held.Contacts.Any(contact => account.Contacts.Any(added => added.Contact.Equals(contact.Contact)))))
        {
            Calls.Add("refused");
            return false;
        }

        await AddAsync(account, cancellationToken);
        return true;
    }

    public ValueTask LetGoAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("let go");
        return ValueTask.CompletedTask;
    }

    public List<Account> Updated { get; } = [];

    public ValueTask UpdateAsync(Account account, CancellationToken cancellationToken = default)
    {
        Calls.Add("update");
        Updated.Add(account);
        Held.RemoveAll(held => held.Id == account.Id);
        Held.Add(account);
        return ValueTask.CompletedTask;
    }

    public ValueTask EndAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
