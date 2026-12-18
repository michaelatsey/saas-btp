using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The accounts' stronger factors: the remaining codes of each account that has one, the one correct code
/// (<see cref="Code"/>), the failed proofs, the account-wide count and its lockout as Identity keeps them, the proofs
/// granted, and every call received.
/// </summary>
internal sealed class FakeFactors : IFactorStore
{
    /// <summary>The correct code of every factor here.</summary>
    public const string Code = "123456789012";

    public Dictionary<AccountId, int> Remaining { get; } = [];

    public List<string> Calls { get; } = [];

    public List<(Guid Session, string Contact, DateTimeOffset At, DateTimeOffset? ContactLockedUntil)> Failures { get; } = [];

    public int AccountFailures { get; set; }

    public DateTimeOffset? AccountLockedUntil { get; set; }

    public List<FactorProof> Proofs { get; } = [];

    public Task<int?> RemainingAsync(AccountId account, CancellationToken cancellationToken)
    {
        Calls.Add("remaining");
        return Task.FromResult(Remaining.TryGetValue(account, out var remaining) ? remaining : (int?)null);
    }

    public Task<IReadOnlyList<string>> RegisterAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        Calls.Add("register");
        if (!Remaining.TryAdd(account, 10))
            throw new InvalidOperationException("The account already has a factor.");
        return Task.FromResult<IReadOnlyList<string>>([.. Enumerable.Range(0, 10).Select(i => $"{i:D12}")]);
    }

    public Task<IReadOnlyList<string>> ReplaceAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        Calls.Add("replace");
        if (!Remaining.ContainsKey(account))
            throw new InvalidOperationException("The account has no factor.");
        Remaining[account] = 10;
        return Task.FromResult<IReadOnlyList<string>>([.. Enumerable.Range(10, 10).Select(i => $"{i:D12}")]);
    }

    public Task RemoveAsync(AccountId account, DateTimeOffset at, Actor by, CancellationToken cancellationToken)
    {
        Calls.Add("remove");
        if (!Remaining.Remove(account))
            throw new InvalidOperationException("The account has no factor.");
        return Task.CompletedTask;
    }

    public Task VoidProofsAsync(AccountId account, CancellationToken cancellationToken)
    {
        Calls.Add("void");
        Proofs.RemoveAll(proof => proof.Account == account && proof.UsedAt is null);
        return Task.CompletedTask;
    }

    public Task<FactorLockState> LockStateAsync(AccountId account, Guid session, string contact, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Calls.Add("locks");
        return Task.FromResult(State(session, contact, now));
    }

    public Task<bool> RedeemAsync(AccountId account, string code, DateTimeOffset at, CancellationToken cancellationToken)
    {
        Calls.Add("redeem");
        if (code != Code || !Remaining.TryGetValue(account, out var remaining) || remaining == 0)
            return Task.FromResult(false);

        Remaining[account] = remaining - 1;
        AccountFailures = 0;
        return Task.FromResult(true);
    }

    public Task<FactorLockState> RecordFailureAsync(AccountId account, Guid session, string contact, DateTimeOffset at, CancellationToken cancellationToken)
    {
        Calls.Add("failure");
        var within = Failures.Count(failure => failure.Contact == contact && failure.At > at - FactorLocks.ContactWindow);
        Failures.Add((session, contact, at, FactorLocks.ContactLockAfter(within + 1, at)));
        if (++AccountFailures >= FactorLocks.AccountFailures)
        {
            AccountLockedUntil = at + FactorLocks.AccountLockDuration;
            AccountFailures = 0;
        }

        return Task.FromResult(State(session, contact, at));
    }

    public Task AddProofAsync(FactorProof proof, CancellationToken cancellationToken)
    {
        Calls.Add("proof");
        Proofs.Add(proof);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FactorProof>> ProofsAsync(AccountId account, Guid session, FactorOperation operation, CancellationToken cancellationToken)
    {
        Calls.Add("proofs");
        return Task.FromResult<IReadOnlyList<FactorProof>>(
            [.. Proofs.Where(proof => proof.Account == account && proof.Session == session && proof.Operation == operation)]);
    }

    public Task UsedAsync(FactorProof proof, CancellationToken cancellationToken)
    {
        Calls.Add("used");
        return Task.CompletedTask;
    }

    private FactorLockState State(Guid session, string contact, DateTimeOffset now) =>
        new(
            Failures.Count(failure => failure.Session == session),
            Failures.Where(failure => failure.Contact == contact).Max(failure => failure.ContactLockedUntil),
            AccountLockedUntil is { } until && now < until ? until : null);
}

/// <summary>The notices: every recording received, by kind and recipients, and the sends asked for.</summary>
internal sealed class FakeNotices : INotices
{
    public List<(MessageKind Kind, IReadOnlyCollection<Contact> To)> Recorded { get; } = [];

    public int Sends { get; private set; }

    /// <summary>Runs as a send starts: a test throws there, as a send cut short would.</summary>
    public Action<CancellationToken>? Sending { get; set; }

    public Task RecordAsync(
        AccountId account,
        IReadOnlyCollection<Contact> heldBefore,
        Message notice,
        DateTimeOffset eventAt,
        RecoveryId? recovery,
        CancellationToken cancellationToken)
    {
        Recorded.Add((notice.Kind, heldBefore));
        return Task.CompletedTask;
    }

    public Task EndRecoveryAsync(RecoveryId recovery, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SendRecordedAsync(CancellationToken cancellationToken)
    {
        Sends++;
        Sending?.Invoke(cancellationToken);
        return Task.CompletedTask;
    }
}

/// <summary>The caller and their sessions: one unit of work that commits whatever the operation returns, and an active session.</summary>
internal sealed class SignedInFakes(SignedInPerson person, string contact = SignInWithCodeBench.P1) : ICaller, ISessionStore
{
    public SignedInPerson? Current => person;

    public Task<string?> SignedInContactAsync(SignedInPerson person, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(contact);

    public Task<TOutcome?> InUnitOfWorkAsync<TOutcome>(Func<CancellationToken, Task<TOutcome?>> operation, CancellationToken cancellationToken = default)
        where TOutcome : class => operation(cancellationToken);

    public Task<bool> HoldAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<bool> EndAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<bool> EndOthersAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
