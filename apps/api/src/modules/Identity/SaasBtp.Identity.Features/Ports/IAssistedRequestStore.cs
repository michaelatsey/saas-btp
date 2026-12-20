using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The assisted requests and their record (contract.md §3.4; TSK-9; ADR-ARCH-050 decision 3, ADR-ARCH-056 decision 1; #286):
/// the console's request, recorded with the code it sends, then what the requester's page does with it, in the one unit of
/// work <see cref="InUnitOfWorkAsync"/> runs.
/// </summary>
internal interface IAssistedRequestStore
{
    /// <summary>
    /// Records a new code for the request's new contact, as <see cref="ISignInCodeStore.RecordAsync"/> does, and the request
    /// with it, in one unit of work of its own, committed: the request's instant is the code's. A refusal records neither.
    /// It reads no account.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">The host's cancellation, not the request's.</param>
    Task<CodeRecording> RecordAsync(AssistedRequest request, CancellationToken cancellationToken = default);

    /// <summary>The request whose code was sent to <paramref name="added"/> at <paramref name="sentAt"/>, or null: that code was another operation's.</summary>
    /// <param name="added">The new contact, whose challenge the caller holds.</param>
    /// <param name="sentAt">The live code's sending instant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<AssistedRequest?> FindAsync(Contact added, DateTimeOffset sentAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds the wait of <paramref name="added"/>, class (c) of ADR-ARCH-057 decision 5, and counts a request against it
    /// unless one counted less than <see cref="AssistedRequest.Period"/> ago, which it does not extend.
    /// </summary>
    /// <returns>Whether it was counted: false when the new contact has had its request.</returns>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    Task<bool> TryCountAsync(Contact added, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes class (e) on the account's row as <see cref="IAccountRepository.HoldForChangeAsync"/> does, so that
    /// <see cref="LetGoAsync"/> can release it before the unit of work ends.
    /// </summary>
    /// <returns>True when the row is held; false when the account no longer exists.</returns>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases the row <see cref="HoldAccountAsync"/> took last, so that another account's is never taken behind it. The
    /// locks taken before it stay held; the caller has written nothing since.
    /// </summary>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    Task LetGoAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds the first row of the record of <paramref name="recovery"/> (ADR-ARCH-050 decision 3): who asked, the new contact,
    /// when, the operator, and the means it would replace. The unit of work writes it with the recovery.
    /// </summary>
    Task AddRecordAsync(Recovery recovery, AssistedRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="operation"/> in one unit of work, flushes what it changed and commits, whatever its outcome: a
    /// refusal keeps the failure it counted. An exception rolls everything back.
    /// </summary>
    Task<TOutcome> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome>> operation, CancellationToken cancellationToken = default)
        where TOutcome : class;
}

/// <summary>An assisted request, as the operator records it.</summary>
/// <param name="Former">The former contact named, held by an account or not.</param>
/// <param name="Added">The new contact, which the code is sent to.</param>
/// <param name="Requester">Who asks, as they name themselves.</param>
/// <param name="Operator">The operator's account.</param>
internal sealed record AssistedRequest(Contact Former, Contact Added, string Requester, Guid Operator)
{
    /// <summary>The longest name a requester gives.</summary>
    public const int MaxRequesterLength = 100;

    /// <summary>A new contact serves one assisted request in this time (ADR-ARCH-056 decision 1).</summary>
    public static readonly TimeSpan Period = TimeSpan.FromDays(30);

    /// <summary>Never a contact nor a name.</summary>
    public override string ToString() => nameof(AssistedRequest);
}
