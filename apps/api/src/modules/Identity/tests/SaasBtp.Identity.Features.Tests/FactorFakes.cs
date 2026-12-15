using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>The accounts' stronger factors: the remaining codes of each account that has one, and every call received.</summary>
internal sealed class FakeFactors : IFactorStore
{
    public Dictionary<AccountId, int> Remaining { get; } = [];

    public List<string> Calls { get; } = [];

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
internal sealed class SignedInFakes(SignedInPerson person) : ICaller, ISessionStore
{
    public SignedInPerson? Current => person;

    public Task<TOutcome?> InUnitOfWorkAsync<TOutcome>(Func<CancellationToken, Task<TOutcome?>> operation, CancellationToken cancellationToken = default)
        where TOutcome : class => operation(cancellationToken);

    public Task<bool> HoldAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<bool> EndAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<bool> EndOthersAsync(SignedInPerson person, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
