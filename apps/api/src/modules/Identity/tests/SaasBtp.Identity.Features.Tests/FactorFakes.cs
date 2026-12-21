using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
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
        CancellationToken cancellationToken) =>
        RecordAsync(account, heldBefore, NoticeContent.Of(notice), eventAt, recovery, cancellationToken);

    public Task RecordAsync(
        AccountId account,
        IReadOnlyCollection<Contact> heldBefore,
        NoticeContent content,
        DateTimeOffset eventAt,
        RecoveryId? recovery,
        CancellationToken cancellationToken)
    {
        Recorded.Add((content.Kind, heldBefore));
        return Task.CompletedTask;
    }

    public Task EndRecoveryAsync(RecoveryId recovery, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EndRecoveryAsync(IReadOnlyCollection<RecoveryId> recoveries, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SendRecordedAsync(CancellationToken cancellationToken)
    {
        Sends++;
        Sending?.Invoke(cancellationToken);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The recoveries: none pending, or one found from a given read on (1 before any row is held, 2 only under the account's
/// row, as one requested meanwhile).
/// </summary>
internal sealed class FakeRecoveries : IRecoveryRepository
{
    /// <summary>The read of <see cref="PendingAsync"/> a pending recovery is found from, counted from 1; null for none.</summary>
    public int? PendingFrom { get; set; }

    /// <summary>The contacts the pending recovery removes; none by default, only the factor.</summary>
    public IReadOnlyList<Contact> Removed { get; set; } = [];

    /// <summary>How many times the pending recovery was read.</summary>
    public int Reads { get; private set; }

    public Task<PendingRecovery?> PendingAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Reads++;
        return Task.FromResult(
            PendingFrom is { } from && Reads >= from
                ? new PendingRecovery(RecoveryId.New(SignInWithCodeBench.Start), RecoveryKind.SelfService, Removed, Removed.Count == 0, SignInWithCodeBench.Start.AddDays(7))
                : null);
    }

    public Task AddAsync(Recovery recovery, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DateTimeOffset?> HoldSelfServiceWaitAsync(string requesterContact, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<RecoveryId>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<Recovery?> FindPendingAsync(RecoveryId recovery, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task EndAsync(Recovery recovery, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task CountStopAsync(string requesterContact, DateTimeOffset endedAt, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<EndedRecovery?> LastEndedAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> TookEffectSinceAsync(Contact contact, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task ResetSelfServiceWaitAsync(string requesterContact, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task DeleteOfAsync(AccountId account, DateTimeOffset endedAt, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>The caller and their sessions: one unit of work that commits whatever the operation returns, and an active session.</summary>
internal sealed class SignedInFakes(SignedInPerson person, string contact = SignInWithCodeBench.P1) : ICaller, ISessionStore
{
    public SignedInPerson? Current => person;

    /// <summary>Whether the caller's session is active at its re-read.</summary>
    public bool Active { get; set; } = true;

    /// <summary>The units of work whose outcome was returned rolled back.</summary>
    public int RolledBack { get; private set; }

    public Task<string?> SignedInContactAsync(SignedInPerson person, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(contact);

    public async Task<TOutcome?> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome?>> operation, Func<TOutcome, bool> rolledBack, CancellationToken cancellationToken = default)
        where TOutcome : class
    {
        var outcome = await operation(cancellationToken);
        if (outcome is not null && rolledBack(outcome))
            RolledBack++;
        return outcome;
    }

    public Task<bool> HoldAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(Active);

    public Task<bool> EndAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<bool> EndOthersAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task EndAllAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
