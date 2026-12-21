using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Contacts;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Factor.Prove;

/// <summary>
/// Proves the caller's stronger factor for one named operation (contract.md §3.2, "Prove the factor"; ADR-ARCH-048
/// decisions 6 and 7; ADR-ARCH-047 decision 3; BP002-AC-21, BP002-AC-35; INV-ACCESS-11 level 2; #279).
/// </summary>
/// <remarks>
/// <para>
/// The body first, before anything is held (contract.md §3.2's order): an operation that is none of the contract's
/// six, a target missing for an operation that has one, given for one that has none, or not a readable contact,
/// and a code that is not 12 ASCII digits are answered 422 naming every field at fault, nothing read, written or
/// counted.
/// </para>
/// <para>
/// Then one unit of work, in the order of ADR-ARCH-057 decision 5: the caller's account row (e) <c>for update</c>,
/// since a proof writes the factor's rows and Identity's lockout columns of that row; then the factor's rows; the
/// caller's session (g) last. Under the account's row, in this order: no factor, 409, nothing written; the locks of
/// ADR-ARCH-047 decision 3 at the instant read once the row is held, the session retired 403 and a contact or
/// account lock 429 with its end, nothing verified or counted; then the code, through Identity's recovery-code
/// redemption. A correct code is used, the account-wide count returned to zero, and a proof granted to the session
/// for the operation and its target, valid 5 minutes. A wrong code is counted per session, per contact and across
/// the account, every tier whatever the others reach, and answered 422, or with the lock it has just reached, as a
/// wrong sign-in code that locks its contact is answered with the lock (<c>CodeChallenge</c>).
/// </para>
/// <para>
/// The target of a <c>removeContact</c> proof may be a phone number whose country has left the destination list (#470):
/// <see cref="ContactReader.Read"/> refuses it, but the account may still hold it, recorded before, and a proof sends
/// nothing to its target. When every other field is usable, it is then read with <see cref="ContactReader.ReadHeld"/>.
/// One the account does not hold is answered the 422 naming <c>target</c>, as <see cref="ContactReader.Read"/>'s
/// refusal: read with no lock first in the unit of work, before the pending recovery (<see cref="RefusedByBodyAsync"/>),
/// then again under the account's row, before the factor is read, so that no code is redeemed or counted for it. The
/// target of every other operation, a new contact, is read with <see cref="ContactReader.Read"/> alone.
/// </para>
/// <para>
/// No notice: a proof changes no means (contract.md §7 lists none). Every outcome is logged once by its class, never
/// the code, the target or an account (contract.md §6).
/// </para>
/// </remarks>
internal sealed partial class ProveFactorHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    IRecoveryRepository recoveries,
    ContactReader contacts,
    IFactorStore factors,
    TimeProvider clock,
    ILogger<ProveFactorHandler> logger)
    : SignedInHandler<ProveFactorOutcome>(caller, accounts, sessions, recoveries)
{
    /// <summary>The operation's field, as the body names it.</summary>
    public const string OperationField = "operation";

    /// <summary>The target's field, as the body names it.</summary>
    public const string TargetField = "target";

    /// <summary>The code's field, as the body names it.</summary>
    public const string CodeField = "code";

    private FactorOperation _operation;
    private Contact? _target;
    private bool _targetHeldOnly;
    private string? _code;

    /// <summary>Proves the factor with <paramref name="code"/> for <paramref name="operation"/> on <paramref name="target"/>.</summary>
    /// <param name="operation">The operation's name; null when missing.</param>
    /// <param name="target">The target contact as written; null when missing.</param>
    /// <param name="code">The code as written; null when missing.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<ProveFactorOutcome?> ProveAsync(string? operation, string? target, string? code, CancellationToken requestAborted)
    {
        List<string> fields = [];
        Contact? read = null;
        if (!FactorOperations.TryParse(operation, out var named))
        {
            fields.Add(OperationField);
        }
        else
        {
            var takes = FactorOperations.TargetOf(named);
            if (target is null)
            {
                if (takes == FactorTarget.Required)
                    fields.Add(TargetField);
            }
            else if (takes == FactorTarget.None)
            {
                fields.Add(TargetField);
            }
            else
            {
                var reading = contacts.Read(target);

                // A number off the list to remove may be held: whether it is, is read in the unit of work.
                _targetHeldOnly = reading.IsFailure && named == FactorOperation.RemoveContact && FactorCode.IsWellFormed(code);
                if (_targetHeldOnly)
                    reading = contacts.ReadHeld(target);
                if (reading.IsFailure)
                    fields.Add(TargetField);
                else
                    read = reading.Value;
            }
        }

        if (!FactorCode.IsWellFormed(code))
            fields.Add(CodeField);
        if (fields.Count > 0)
            return Came(new ProveFactorOutcome.Unusable(fields));

        (_operation, _target, _code) = (named, read, code);
        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        return outcome;
    }

    /// <inheritdoc />
    protected override ProveFactorOutcome WhileRecoveryPending { get; } = new ProveFactorOutcome.RecoveryPending();

    /// <inheritdoc />
    protected override async Task<ProveFactorOutcome?> RefusedByBodyAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _targetHeldOnly && !await HeldContacts.HoldsAsync(Accounts, person.Account, _target!, cancellationToken).ConfigureAwait(false)
            ? TargetNotUsable
            : null;

    /// <inheritdoc />
    protected override bool WritesNothing(ProveFactorOutcome outcome) => outcome is ProveFactorOutcome.Unusable;

    /// <summary>The 422 of a target that cannot be read, nothing else at fault.</summary>
    private static ProveFactorOutcome TargetNotUsable => new ProveFactorOutcome.Unusable([TargetField]);

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<ProveFactorOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        // Lost since the reading with no lock: answered as one the account never held, before the factor is read.
        if (_targetHeldOnly && !await HeldContacts.HoldsUnderRowAsync(Accounts, person.Account, _target!, cancellationToken).ConfigureAwait(false))
            return TargetNotUsable;

        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is null)
            return new ProveFactorOutcome.NoFactor();

        // Read once the account's row is held: the wait for it does not make an ended lock still run.
        var now = clock.GetUtcNow();
        var contact = await FactorProofs.SignedInContactAsync(Sessions, person, cancellationToken).ConfigureAwait(false);
        var locks = await factors.LockStateAsync(person.Account, person.Session, contact, now, cancellationToken).ConfigureAwait(false);
        if (Refusal(locks.At(now)) is { } refused)
            return refused;

        if (await factors.RedeemAsync(person.Account, _code!, now, cancellationToken).ConfigureAwait(false))
        {
            await factors.AddProofAsync(FactorProof.Grant(person.Account, person.Session, _operation, _target, now), cancellationToken).ConfigureAwait(false);
            return new ProveFactorOutcome.Proved();
        }

        var after = await factors.RecordFailureAsync(person.Account, person.Session, contact, now, cancellationToken).ConfigureAwait(false);
        return Refusal(after.At(now)) ?? new ProveFactorOutcome.Wrong();
    }

    private static ProveFactorOutcome? Refusal(FactorLock state) =>
        state switch
        {
            FactorLock.Retired => new ProveFactorOutcome.Retired(),
            FactorLock.Locked locked => new ProveFactorOutcome.Locked(locked.RetryAt),
            _ => null,
        };

    private ProveFactorOutcome Came(ProveFactorOutcome outcome)
    {
        Came(logger, outcome.GetType().Name);
        return outcome;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Proving the factor came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}
