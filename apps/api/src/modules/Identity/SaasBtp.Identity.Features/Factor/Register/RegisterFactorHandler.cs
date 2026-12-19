using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Factor.Register;

/// <summary>
/// Registers the caller's stronger factor with a code for every contact of their account (TSK-5; contract.md
/// §3.2, "Register the factor"; BP002-AC-29; ADR-ARCH-048 decision 1; #278).
/// </summary>
/// <remarks>
/// <para>
/// The pairs are read, held and verified by <see cref="EveryContactCodes"/>, shared with the replacement and the
/// removal (#280): more than its maximum is answered 422 for <c>codes</c>, none read (ADR-ARCH-078); otherwise
/// read first, up to the first malformed one: a missing pair, an unreadable contact, a malformed code or a contact given twice is a malformed field, answered 422 for its position. The first fault in the body
/// is the one answered, whatever makes it faulty (contract.md §3.2, codes in a body): a malformed first pair is
/// answered with nothing held or counted, as <see cref="AddContactHandler"/> answers a malformed pair, since
/// holding creates the row of a contact that never asked for a code; a malformed pair after others is answered
/// only once their codes are verified, and only the pairs before it are held.
/// </para>
/// <para>
/// Then one unit of work, in the order of ADR-ARCH-057 decision 5: the code challenge (b) of every pair read, in
/// ascending byte-wise order of the normalized value, as the challenges' repository requires; the codes verified
/// in the order of the body, stopping at the first that is not correct, which is answered 422, 410 or 429 with its
/// failure counted, the pairs before it not used and those after it not verified; when every code read is correct
/// and a malformed pair followed them, it is answered 422 for its position, no code used (contract.md §3.2, codes
/// in a body). That answer is built from the challenges alone, before any account but the caller's is read, so it is
/// the same whether another account holds the contact or none does (contract.md §4). Then the caller's row (e)
/// <c>for update</c>, which serializes the registrations of one account and the additions of a contact; under
/// it, 409 when the account already has a factor, 403 when a contact of the account has no pair (a pair for a
/// contact the account does not hold proves nothing and is not used). Otherwise the factor is registered, the
/// code of every contact of the account used at the instant it was verified, and the "Factor registered" notice
/// recorded to each of them (BP002-AC-29); once the unit of work has committed, the notices are sent on the
/// host's stop (ADR-ARCH-066), and a send cut short by that stop leaves them to the retries, the registration
/// still answered with its codes. Then the caller's session, (g).
/// </para>
/// <para>
/// Every outcome is logged once by its class, never a contact, a code or a factor's code (contract.md §6).
/// </para>
/// </remarks>
internal sealed partial class RegisterFactorHandler(
    ICaller caller,
    IAccountRepository accounts,
    ISessionStore sessions,
    IRecoveryRepository recoveries,
    ContactReader contacts,
    ICodeChallengeRepository challenges,
    CodeTries verifier,
    IFactorStore factors,
    INotices notices,
    TimeProvider clock,
    ILogger<RegisterFactorHandler> logger)
    : SignedInHandler<RegisterFactorOutcome>(caller, accounts, sessions, recoveries)
{
    private readonly EveryContactCodes _codes = new(contacts, challenges, verifier);

    /// <summary>Registers the factor with <paramref name="codes"/>.</summary>
    /// <param name="codes">The pairs as received; null when missing.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The outcome, committed, or null when the caller's session has ended: nothing written.</returns>
    public async Task<RegisterFactorOutcome?> RegisterAsync(
        IReadOnlyList<ReceivedContactCode?>? codes, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        _codes.Read(codes ?? []);

        // Too many pairs: none is read, and nothing is held.
        if (_codes.TooMany)
        {
            Came(logger, nameof(RegisterFactorOutcome.TooManyCodes));
            return new RegisterFactorOutcome.TooManyCodes();
        }

        // A malformed first pair: no earlier code can be the first fault, and nothing is held.
        if (_codes.MalformedFirst)
        {
            Came(logger, nameof(RegisterFactorOutcome.Wrong));
            return new RegisterFactorOutcome.Wrong(0);
        }

        var outcome = await HandleAsync(requestAborted).ConfigureAwait(false);
        Came(logger, outcome?.GetType().Name ?? "SessionEnded");
        if (outcome is RegisterFactorOutcome.Registered)
        {
            // The codes exist only in this answer, and the factor is committed: a send cut short by the host's
            // stop must not turn it into a failure. The notices stay recorded, and the scheduler's NoticeRetries
            // sends them (ADR-ARCH-066).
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
    protected override RegisterFactorOutcome WhileRecoveryPending { get; } = new RegisterFactorOutcome.RecoveryPending();

    /// <inheritdoc />
    protected override Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _codes.HoldAndVerifyAsync(cancellationToken);

    /// <inheritdoc />
    protected override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async Task<RegisterFactorOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        _codes.Fault switch
        {
            null => await RegisterAsync(person, cancellationToken).ConfigureAwait(false),
            CodesFault.Wrong wrong => new RegisterFactorOutcome.Wrong(wrong.Index),
            CodesFault.Expired => new RegisterFactorOutcome.Expired(),
            CodesFault.Locked locked => new RegisterFactorOutcome.Locked(locked.RetryAt),
            _ => throw new InvalidOperationException("A code came to an outcome the registration does not answer."),
        };

    private async Task<RegisterFactorOutcome> RegisterAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        if (await factors.RemainingAsync(person.Account, cancellationToken).ConfigureAwait(false) is not null)
            return new RegisterFactorOutcome.AlreadyRegistered();

        var account = await Accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("An account whose row is held has no contact.");

        var proved = _codes.ProvingEvery(account.Contacts.Select(held => held.Contact));
        if (proved is null)
            return new RegisterFactorOutcome.NotEveryContact();

        var at = clock.GetUtcNow();
        var codes = await factors.RegisterAsync(
            account.Id, at, new Actor(person.Account.Value.ToString("D")), cancellationToken).ConfigureAwait(false);
        EveryContactCodes.Use(proved);

        await notices.RecordAsync(
            account.Id, [.. account.Contacts.Select(held => held.Contact)], Message.FactorRegistered(at), at, null, cancellationToken)
            .ConfigureAwait(false);
        return new RegisterFactorOutcome.Registered(codes);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Registering the factor came to {Class}")]
    private static partial void Came(ILogger logger, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The factor's notices were left to the retries: the host is stopping")]
    private static partial void SendLeftToRetries(ILogger logger);
}
