using System.Net;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Contacts.RequestCode;

/// <summary>
/// Asks, signed in, for a code for a contact (TSK-3; contract.md §3.2, "Ask for a code for a contact";
/// ADR-ARCH-057 decision 7; ADR-ARCH-055 decision 1; #276), for an account without a stronger factor.
/// </summary>
/// <remarks>
/// <para>
/// In order: the contact read, on the request's cancellation; when the request carries a token, the check
/// (<see cref="ISignedInCodeStore.CheckAsync"/>, rolled back) and, for a contact the check does not find held,
/// Siteverify under <see cref="NewContactCodeAction"/>, before any unit of work; a contact the check finds held
/// has its token neither verified nor accepted (the maintainer's direction of 2026-12-14 at 19:29; ADR-ARCH-057
/// decision 7: "no Turnstile token: the person is signed in."). Siteverify's verdict is only carried into the
/// recording, which decides again under its locks (<see cref="ISignedInCodeStore.RecordAsync"/>), on the host's
/// stop (F7 of #270). Then the code is sent, on the host's stop: a definite rejection by the provider withdraws
/// only that unsent code, as at sign-in (the maintainer's direction on #270, which #395 holds), without reading
/// the session again, so that a code never sent takes no request time; <c>Unavailable</c>, or a send that
/// throws, keeps it.
/// </para>
/// <para>
/// While a recovery of the account is pending, the request is refused 409, before Siteverify when it carries a token
/// and in any case by the recording, under the account's row and rolled back (BP002-R12, #281).
/// </para>
/// <para>
/// Every answer is built without reading any account but the caller's, the same for a contact no account holds
/// and for another account's contact (BP002-AC-24, contract.md §4). Every refusal is logged once by class,
/// never the contact, the token or the code.
/// </para>
/// </remarks>
internal sealed partial class RequestContactCodeHandler(
    ICaller caller,
    ContactReader contacts,
    ITurnstileVerifier turnstile,
    ISignedInCodeStore store,
    ISignInCodeStore codes,
    IMessageDelivery delivery,
    TimeProvider clock,
    ILogger<RequestContactCodeHandler> logger)
{
    /// <summary>
    /// The Turnstile action of a signed-in code request for a contact the account does not hold, which the
    /// widget's answer must carry (ADR-ARCH-055 decision 1); the identity host's check page renders the widget
    /// with it (#317).
    /// </summary>
    public const string NewContactCodeAction = "new_contact_code";

    /// <summary>The request's first phase, on the request's cancellation: the contact, the check and Siteverify.</summary>
    /// <param name="contact">The contact as written; null when missing.</param>
    /// <param name="turnstileToken">The widget's token; null or blank when missing.</param>
    /// <param name="client">The client's address.</param>
    /// <param name="requestAborted">The request's cancellation.</param>
    /// <returns>The answer that ends the request, or what the recording is to take.</returns>
    public async Task<ContactCodeAcceptance> AcceptAsync(string? contact, string? turnstileToken, IPAddress? client, CancellationToken requestAborted)
    {
        if (caller.Current is not { } person)
            return new ContactCodeAcceptance.Answered(ContactCodeAnswer.SessionEnded.Instance);

        var read = contacts.Read(contact);
        if (read.IsFailure)
        {
            Refused(logger, 422, "contact not usable");
            return new ContactCodeAcceptance.Answered(ContactCodeAnswer.ContactNotUsable.Instance);
        }

        // Without a token nothing is verified here: the recording reads the pending recovery itself.
        var check = string.IsNullOrWhiteSpace(turnstileToken)
            ? (ContactCheck?)null
            : await store.CheckAsync(person, read.Value, requestAborted).ConfigureAwait(false);
        if (check == ContactCheck.RecoveryPending)
        {
            Refused(logger, 409, "recovery pending");
            return new ContactCodeAcceptance.Answered(ContactCodeAnswer.RecoveryPending.Instance);
        }

        string? passed = null;
        if (check == ContactCheck.NotHeld
            && await turnstile.VerifyAsync(turnstileToken!, NewContactCodeAction, client, requestAborted).ConfigureAwait(false) == TurnstileVerdict.Passed)
        {
            passed = turnstileToken;
        }

        return new ContactCodeAcceptance.Accepted(person, read.Value, passed, client);
    }

    /// <summary>The request's second phase, on the host's stop: the recording, the send and a withdrawal.</summary>
    /// <param name="accepted">What <see cref="AcceptAsync"/> came to.</param>
    /// <param name="hostStopped">The host's stop, which ends with the host, not with the request.</param>
    /// <returns>The answer.</returns>
    /// <param name="newContactOnly">Whether only a contact the account does not hold is accepted (#319): see <see cref="ISignedInCodeStore.RecordAsync"/>.</param>
    public async Task<ContactCodeAnswer> IssueAsync(ContactCodeAcceptance.Accepted accepted, CancellationToken hostStopped, bool newContactOnly = false)
    {
        ArgumentNullException.ThrowIfNull(accepted);

        switch (await store.RecordAsync(accepted.Person, accepted.Contact, accepted.PassedToken, accepted.Client, newContactOnly, hostStopped).ConfigureAwait(false))
        {
            case null:
                return ContactCodeAnswer.SessionEnded.Instance;

            case SignedInRecording.CheckFailed:
                Refused(logger, 403, "check failed");
                return ContactCodeAnswer.CheckFailed.Instance;

            case SignedInRecording.RecoveryPending:
                Refused(logger, 409, "recovery pending");
                return ContactCodeAnswer.RecoveryPending.Instance;

            case SignedInRecording.Refused refused:
                Refused(logger, 429, "limit");
                return new ContactCodeAnswer.TooManyAttempts(RetryAfter.Seconds(clock.GetUtcNow(), refused.RetryAt));

            case SignedInRecording.Recorded recorded:
                return await SendAsync(accepted.Contact, recorded.Recording, hostStopped).ConfigureAwait(false);

            default:
                throw new InvalidOperationException("A signed-in code request came to a recording the handler does not answer.");
        }
    }

    private async Task<ContactCodeAnswer> SendAsync(Contact contact, CodeRecording.Recorded recorded, CancellationToken hostStopped)
    {
        var sent = await delivery.SendAsync(contact, Message.Code(recorded.Code), hostStopped).ConfigureAwait(false);
        if (sent.IsSuccess)
            return ContactCodeAnswer.Sent.Instance;

        if (IsDefinite(sent.Error))
        {
            await codes.WithdrawAsync(contact, recorded.Hash, hostStopped).ConfigureAwait(false);
            NotSent(logger, 500, "send refused, code withdrawn");
            return ContactCodeAnswer.NotSent.Instance;
        }

        NotSent(logger, 500, "send unavailable, code kept");
        return ContactCodeAnswer.NotSent.Instance;
    }

    /// <summary>Whether the provider did not, or could not, send the message: the code was never delivered.</summary>
    private static bool IsDefinite(MicroKit.Result.IError error) =>
        error.Code == DeliveryErrors.Refused.Code
        || error.Code == DeliveryErrors.OffDestinationList.Code
        || error.Code == DeliveryErrors.NotConfigured.Code;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Signed-in code request refused, answered {Status}: {Class}")]
    private static partial void Refused(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Signed-in code not sent, answered {Status}: {Class}")]
    private static partial void NotSent(ILogger logger, int status, string @class);
}

/// <summary>What the first phase of a signed-in code request comes to.</summary>
internal abstract record ContactCodeAcceptance
{
    private ContactCodeAcceptance()
    {
    }

    /// <summary>The request ends with this answer.</summary>
    internal sealed record Answered(ContactCodeAnswer Answer) : ContactCodeAcceptance;

    /// <summary>The request goes on to its recording.</summary>
    /// <param name="Person">The caller.</param>
    /// <param name="Contact">The contact read.</param>
    /// <param name="PassedToken">The token Siteverify passed, or null.</param>
    /// <param name="Client">The client's address.</param>
    internal sealed record Accepted(SignedInPerson Person, Contact Contact, string? PassedToken, IPAddress? Client) : ContactCodeAcceptance;
}

/// <summary>The answer to a signed-in code request (contract.md §3.2).</summary>
internal abstract record ContactCodeAnswer
{
    private ContactCodeAnswer()
    {
    }

    /// <summary>202: a code was sent.</summary>
    internal sealed record Sent : ContactCodeAnswer
    {
        public static readonly Sent Instance = new();

        private Sent()
        {
        }
    }

    /// <summary>422: neither a mobile number of the destination list nor an e-mail address.</summary>
    internal sealed record ContactNotUsable : ContactCodeAnswer
    {
        public static readonly ContactNotUsable Instance = new();

        private ContactNotUsable()
        {
        }
    }

    /// <summary>403: a contact the account does not hold, without a token accepted now.</summary>
    internal sealed record CheckFailed : ContactCodeAnswer
    {
        public static readonly CheckFailed Instance = new();

        private CheckFailed()
        {
        }
    }

    /// <summary>409: a recovery of the account is pending (BP002-R12); nothing verified, counted, recorded or sent.</summary>
    internal sealed record RecoveryPending : ContactCodeAnswer
    {
        public static readonly RecoveryPending Instance = new();

        private RecoveryPending()
        {
        }
    }

    /// <summary>429: a limit refuses; nothing sent.</summary>
    /// <param name="RetryAfterSeconds">The delta-seconds of <c>Retry-After</c>, at least 1.</param>
    internal sealed record TooManyAttempts(long RetryAfterSeconds) : ContactCodeAnswer;

    /// <summary>500: the code was recorded but the provider did not take it.</summary>
    internal sealed record NotSent : ContactCodeAnswer
    {
        public static readonly NotSent Instance = new();

        private NotSent()
        {
        }
    }

    /// <summary>401: the caller's session has ended; nothing written.</summary>
    internal sealed record SessionEnded : ContactCodeAnswer
    {
        public static readonly SessionEnded Instance = new();

        private SessionEnded()
        {
        }
    }
}
