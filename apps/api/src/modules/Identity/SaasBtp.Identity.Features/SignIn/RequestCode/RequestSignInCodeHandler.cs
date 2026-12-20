using System.Net;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.SignIn.RequestCode;

/// <summary>
/// Asks for a sign-in code (TSK-1; contract.md §3.1, §4, §5; #395): reads the contact, checks the
/// Turnstile token, accepts it once, takes the per-IP permit, records and counts the code, and sends it.
/// It reads nothing of an account (BP002-R2): every answer is the same whether or not an account holds
/// the contact.
/// </summary>
/// <remarks>
/// <para>
/// Two phases. <see cref="AcceptAsync"/> runs on the request's cancellation: the contact, Turnstile
/// (ADR-ARCH-055 decision 1) and the token's acceptance, committed in a unit of work of its own before the
/// permit is taken, so that a token that took a permit can never be accepted again (F6 of #270).
/// <see cref="IssueAsync"/> runs on the host's cancellation, never the client's (F7): the per-IP permit
/// (ADR-ARCH-055 decision 4), the code's unit of work, the send and a withdrawal.
/// </para>
/// <para>
/// After the code's unit of work commits: a definite rejection by the provider withdraws only the unsent
/// code, the code it replaced staying voided (the maintainer's direction on #270); <c>Unavailable</c>
/// keeps it, since it may have been sent; a send that throws is left as <c>Unavailable</c> (the
/// maintainer's direction on #395) and reaches the endpoint's boundary. The day's count stays taken in
/// all three. Every refusal is logged once by class, never the contact, the token or the code.
/// </para>
/// </remarks>
internal sealed partial class RequestSignInCodeHandler(
    ContactReader contacts,
    ITurnstileVerifier turnstile,
    ISignInCodeStore store,
    IClientAddressLimit addresses,
    IMessageDelivery delivery,
    TimeProvider clock,
    ILogger<RequestSignInCodeHandler> logger)
{
    /// <summary>
    /// The Turnstile action of a sign-in code request, which the widget's answer must carry
    /// (ADR-ARCH-055 decision 1); the sign-in pages render the widget with it (#318).
    /// </summary>
    public const string SignInCodeAction = "sign_in_code";

    /// <summary>Steps 2 to 4 of the request, on the request's cancellation.</summary>
    /// <param name="contact">The contact as written; null when missing.</param>
    /// <param name="turnstileToken">The widget's token; null when missing.</param>
    /// <param name="client">The client's address, as the host's pipeline settled it.</param>
    /// <param name="requestAborted">The request's cancellation.</param>
    /// <returns>An answer that ends the request, or the request accepted for <see cref="IssueAsync"/>.</returns>
    public async Task<SignInCodeAcceptance> AcceptAsync(string? contact, string? turnstileToken, IPAddress? client, CancellationToken requestAborted)
    {
        var read = contacts.Read(contact);
        if (read.IsFailure)
        {
            Refused(logger, 422, "contact not usable");
            return new SignInCodeAcceptance.Answered(SignInCodeAnswer.ContactNotUsable.Instance);
        }

        if (await turnstile.VerifyAsync(turnstileToken, SignInCodeAction, client, requestAborted).ConfigureAwait(false) != TurnstileVerdict.Passed)
        {
            Refused(logger, 403, "Turnstile refused");
            return new SignInCodeAcceptance.Answered(SignInCodeAnswer.CheckFailed.Instance);
        }

        if (await store.AcceptTokenAsync(turnstileToken!, requestAborted).ConfigureAwait(false) != TokenAcceptance.Accepted)
        {
            Refused(logger, 403, "token repeated");
            return new SignInCodeAcceptance.Answered(SignInCodeAnswer.CheckFailed.Instance);
        }

        return new SignInCodeAcceptance.Accepted(read.Value, client);
    }

    /// <summary>Steps 5 to 9 of the request, on the host's cancellation.</summary>
    /// <param name="accepted">What <see cref="AcceptAsync"/> accepted.</param>
    /// <param name="hostStopped">The host's cancellation, which ends with the host, not with the request.</param>
    /// <returns>The answer.</returns>
    public async Task<SignInCodeAnswer> IssueAsync(SignInCodeAcceptance.Accepted accepted, CancellationToken hostStopped)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        var contact = accepted.Contact;

        if (addresses.TryAcquire(accepted.Client) is AddressPermit.Refused permit)
        {
            var others = await store.RefusalAsync(contact, hostStopped).ConfigureAwait(false);
            Refused(logger, 429, "per-IP limit");
            return TooMany(RetryAfter.Latest(permit.RetryAt, others));
        }

        switch (await store.RecordAsync(contact, hostStopped).ConfigureAwait(false))
        {
            case CodeRecording.ContactRefused refused:
                Refused(logger, 429, "contact limit");
                return TooMany(refused.RetryAt);

            case CodeRecording.CeilingReached reached:
                Refused(logger, 429, "daily ceiling");
                return TooMany(reached.RetryAt);

            case CodeRecording.Recorded recorded:
                return await SendAsync(contact, recorded, hostStopped).ConfigureAwait(false);

            default:
                throw new InvalidOperationException("A code request came to a recording the handler does not answer.");
        }
    }

    private async Task<SignInCodeAnswer> SendAsync(Contact contact, CodeRecording.Recorded recorded, CancellationToken hostStopped)
    {
        var sent = await delivery.SendAsync(contact, Message.Code(recorded.Code), hostStopped).ConfigureAwait(false);
        if (sent.IsSuccess)
            return new SignInCodeAnswer.Sent(recorded.SentAt);

        if (IsDefinite(sent.Error))
        {
            await store.WithdrawAsync(contact, recorded.Hash, hostStopped).ConfigureAwait(false);
            NotSent(logger, 500, "send refused, code withdrawn");
            return SignInCodeAnswer.NotSent.Instance;
        }

        NotSent(logger, 500, "send unavailable, code kept");
        return SignInCodeAnswer.NotSent.Instance;
    }

    /// <summary>Whether the provider did not, or could not, send the message: the code was never delivered.</summary>
    internal static bool IsDefinite(MicroKit.Result.IError error) =>
        error.Code == DeliveryErrors.Refused.Code
        || error.Code == DeliveryErrors.OffDestinationList.Code
        || error.Code == DeliveryErrors.NotConfigured.Code;

    private SignInCodeAnswer.TooManyAttempts TooMany(DateTimeOffset retryAt) =>
        new(RetryAfter.Seconds(clock.GetUtcNow(), retryAt));

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Sign-in code request refused, answered {Status}: {Class}")]
    private static partial void Refused(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Sign-in code not sent, answered {Status}: {Class}")]
    private static partial void NotSent(ILogger logger, int status, string @class);
}

/// <summary>What the first phase of a sign-in code request comes to.</summary>
internal abstract record SignInCodeAcceptance
{
    private SignInCodeAcceptance()
    {
    }

    /// <summary>The request ends with this answer.</summary>
    internal sealed record Answered(SignInCodeAnswer Answer) : SignInCodeAcceptance;

    /// <summary>The contact is usable and the token accepted, committed.</summary>
    /// <param name="Contact">The contact read.</param>
    /// <param name="Client">The client's address.</param>
    internal sealed record Accepted(Contact Contact, IPAddress? Client) : SignInCodeAcceptance;
}

/// <summary>The answer to a sign-in code request (contract.md §3.1).</summary>
internal abstract record SignInCodeAnswer
{
    private SignInCodeAnswer()
    {
    }

    /// <summary>202: a code was sent.</summary>
    /// <param name="SentAt">The code's sending instant, its issuance, which the sign-in pages bind their flow to (#318).</param>
    internal sealed record Sent(DateTimeOffset SentAt) : SignInCodeAnswer;

    /// <summary>422: neither a mobile number of the destination list nor an e-mail address.</summary>
    internal sealed record ContactNotUsable : SignInCodeAnswer
    {
        public static readonly ContactNotUsable Instance = new();

        private ContactNotUsable()
        {
        }
    }

    /// <summary>403: Turnstile refused, Siteverify failing, or a token accepted before.</summary>
    internal sealed record CheckFailed : SignInCodeAnswer
    {
        public static readonly CheckFailed Instance = new();

        private CheckFailed()
        {
        }
    }

    /// <summary>429: a limit refuses; nothing sent.</summary>
    /// <param name="RetryAfterSeconds">The delta-seconds of <c>Retry-After</c>, at least 1.</param>
    internal sealed record TooManyAttempts(long RetryAfterSeconds) : SignInCodeAnswer;

    /// <summary>500: the code was recorded but the provider did not take it.</summary>
    internal sealed record NotSent : SignInCodeAnswer
    {
        public static readonly NotSent Instance = new();

        private NotSent()
        {
        }
    }
}
