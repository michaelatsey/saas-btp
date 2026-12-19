using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Factor.Change;

/// <summary>
/// Replaces or removes the caller's stronger factor, with a proof of it for that operation or with a code for every
/// contact of the account (TSK-5; contract.md §3.2, "Replace the factor", "Remove the factor"; BP002-R7, BP002-R15;
/// BP002-AC-32 to BP002-AC-34; ADR-ARCH-048 decisions 1, 4 and 6; #280).
/// </summary>
/// <remarks>
/// <para>
/// Without codes (no body, or a body without <c>codes</c>), nothing is held before the account: under the caller's
/// account row (e) held <c>for update</c>, the caller's session must have a proof for <c>replaceFactor</c> or
/// <c>removeFactor</c> that serves now with no lock of the factor running (<see cref="FactorProofs"/>), or the change
/// is answered 403 "Stronger authentication or every contact is required.", nothing written; a proof that serves on
/// an account that no longer has a factor is answered 409, the proof not used. A proof for the other operation does
/// not serve (BP002-AC-35).
/// </para>
/// <para>
/// With codes, the pairs are read, held and verified as the registration's (<see cref="EveryContactCodes"/>): more
/// than its maximum 422 for <c>codes</c>, none read (ADR-ARCH-078); a malformed first pair 422 with nothing held;
/// then the code challenges (b); the first fault answered 422, 410 or 429, a wrong code's failure counted. Then, under the account row, 403 when a contact of the account has no pair,
/// then 409 "The account has no stronger factor." when it has none: a correct code for every contact of an account
/// without a factor (the maintainer's direction on #280); no code used either way. A request with codes uses no
/// proof.
/// </para>
/// <para>
/// Otherwise the change runs in the same unit of work: the factor's codes replaced by a new set, or the factor
/// removed; the code of every contact used at the instant it was verified, or the proof used at the instant it was
/// found to serve; every other unused proof of the account voided, of every session, since a proof proves the factor
/// it was granted under; and the "Factor replaced" or "Factor removed" notice recorded to every contact of the
/// account (BP002-R15). Once the unit of work has committed, the notices are sent on the host's stop
/// (ADR-ARCH-066), a send cut short by that stop leaving them to the retries. Then the caller's session, (g).
/// </para>
/// <para>Every outcome is logged once by its class, never a contact, a code or a factor's code (contract.md §6).</para>
/// </remarks>
internal sealed partial class ChangeFactorHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    IRecoveryRepository recoveries,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IFactorStore factors,
    FactorProofs proofs,
    INotices notices,
    TimeProvider clock,
    ILogger<ChangeFactorHandler> logger)
    : SignedInHandler<ChangeFactorOutcome>(caller, accounts, sessions, recoveries)
{
    private readonly EveryContactCodes _codes = new(contacts, challenges, verifier);
    private FactorChange _change;
    private bool _withCodes;
    private DateTimeOffset _at;

    /// <summary>Runs <paramref name="change"/> with <paramref name="codes"/>, or with a factor proof when they are null.</summary>
    /// <param name="change">The change.</param>
    /// <param name="codes">The pairs as received; null when the body gives none, a factor proof then required.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<ChangeFactorOutcome?> ChangeAsync(
        FactorChange change, IReadOnlyList<ReceivedContactCode?>? codes, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        _change = change;
        _withCodes = codes is not null;
        if (codes is not null)
        {
            _codes.Read(codes);

            // Too many pairs: none is read, and nothing is held.
            if (_codes.TooMany)
            {
                Came(logger, _change, nameof(ChangeFactorOutcome.TooManyCodes));
                return new ChangeFactorOutcome.TooManyCodes();
            }

            // A malformed first pair: no earlier code can be the first fault, and nothing is held.
            if (_codes.MalformedFirst)
            {
                Came(logger, _change, nameof(ChangeFactorOutcome.Wrong));
                return new ChangeFactorOutcome.Wrong(0);
            }
        }

        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, _change, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is ChangeFactorOutcome.Replaced or ChangeFactorOutcome.Removed)
        {
            // The change is committed, and a replacement's codes exist only in this answer: a send cut short by the
            // host's stop must not turn it into a failure. The notices stay recorded, and the scheduler's
            // NoticeRetries sends them (ADR-ARCH-066).
            try
            {
                await notices.SendRecordedAsync(hostStopped).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (hostStopped.IsCancellationRequested)
            {
                SendLeftToRetries(logger);
            }
        }

        return outcome;
    }

    /// <inheritdoc />
    protected override ChangeFactorOutcome WhileRecoveryPending { get; } = new ChangeFactorOutcome.RecoveryPending();

    /// <inheritdoc />
    protected override Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _withCodes ? _codes.HoldAndVerifyAsync(cancellationToken) : Task.CompletedTask;

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<ChangeFactorOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        if (!_withCodes)
            return await ChangeWithProofAsync(person, cancellationToken).ConfigureAwait(false);

        return _codes.Fault switch
        {
            null => await ChangeWithCodesAsync(person, cancellationToken).ConfigureAwait(false),
            CodesFault.Wrong wrong => new ChangeFactorOutcome.Wrong(wrong.Index),
            CodesFault.Expired => new ChangeFactorOutcome.Expired(),
            CodesFault.Locked locked => new ChangeFactorOutcome.Locked(locked.RetryAt),
            _ => throw new InvalidOperationException("A code came to an outcome the change does not answer."),
        };
    }

    private async Task<ChangeFactorOutcome> ChangeWithProofAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Under the caller's row held for update: a proof, a registration or another change, which hold it the same
        // way, is either committed and seen here, or waits for this change's end.
        var operation = _change == FactorChange.Replace ? FactorOperation.ReplaceFactor : FactorOperation.RemoveFactor;
        var proof = await proofs.FindAsync(person, operation, null, cancellationToken).ConfigureAwait(false);
        if (proof is null)
            return new ChangeFactorOutcome.NotProved();
        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is null)
            return new ChangeFactorOutcome.NoFactor();

        var account = await HeldAccountAsync(person, cancellationToken).ConfigureAwait(false);
        var outcome = await ChangeAsync(account, person, cancellationToken).ConfigureAwait(false);
        await proofs.UseAsync(proof, cancellationToken).ConfigureAwait(false);
        await factors.VoidProofsAsync(account.Id, cancellationToken).ConfigureAwait(false);
        await RecordAsync(account, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private async Task<ChangeFactorOutcome> ChangeWithCodesAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Every contact proved first, as the codes and proofs come before the operation's own refusals (contract.md
        // §3.2): the 409 answers only a correct code for every contact (the maintainer's direction on #280).
        var account = await HeldAccountAsync(person, cancellationToken).ConfigureAwait(false);
        var proved = _codes.ProvingEvery(account.Contacts.Select(held => held.Contact));
        if (proved is null)
            return new ChangeFactorOutcome.NotProved();
        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is null)
            return new ChangeFactorOutcome.NoFactor();

        var outcome = await ChangeAsync(account, person, cancellationToken).ConfigureAwait(false);
        EveryContactCodes.Use(proved);
        await factors.VoidProofsAsync(account.Id, cancellationToken).ConfigureAwait(false);
        await RecordAsync(account, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private async Task<Account> HeldAccountAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("An account whose row is held has no contact.");

    private async Task<ChangeFactorOutcome> ChangeAsync(Account account, SignedInPerson person, CancellationToken cancellationToken)
    {
        _at = clock.GetUtcNow();
        var by = new Actor(person.Account.Value.ToString("D"));
        if (_change == FactorChange.Replace)
            return new ChangeFactorOutcome.Replaced(await factors.ReplaceAsync(account.Id, _at, by, cancellationToken).ConfigureAwait(false));

        await factors.RemoveAsync(account.Id, _at, by, cancellationToken).ConfigureAwait(false);
        return new ChangeFactorOutcome.Removed();
    }

    private Task RecordAsync(Account account, CancellationToken cancellationToken) =>
        notices.RecordAsync(
            account.Id,
            [.. account.Contacts.Select(held => held.Contact)],
            _change == FactorChange.Replace ? Message.FactorReplaced(_at) : Message.FactorRemoved(_at),
            _at,
            null,
            cancellationToken);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Changing the factor ({Change}) came to {Class}")]
    private static partial void Came(ILogger logger, FactorChange change, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The factor's notices were left to the retries: the host is stopping")]
    private static partial void SendLeftToRetries(ILogger logger);
}
