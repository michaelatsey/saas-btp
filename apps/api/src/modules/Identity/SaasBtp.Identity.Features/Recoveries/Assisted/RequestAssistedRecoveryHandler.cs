using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Recoveries.Assisted;

/// <summary>
/// The console's "record an assisted request" (TSK-9; contract.md §3.4; ADR-ARCH-050 decisions 2 and 5; #286): the operator
/// gives the former contact, the new one and who asks; a code goes to the new contact, with the page it is entered on.
/// </summary>
/// <remarks>
/// <para>
/// In this order: the request read; the Turnstile token verified, with the action of a code proving a new contact, which
/// the check page's widget carries (ADR-ARCH-059 decision 7), and accepted once (ADR-ARCH-055 decision 1); the code and the
/// request recorded together under the new contact's limits and the day's ceiling; the code sent, and withdrawn when the
/// provider definitely refused it. The accepted part runs on the host's stop.
/// </para>
/// <para>
/// No limit per client address applies, and the request counts in none: the address seen is the operator's (ADR-ARCH-056
/// decision 1).
/// </para>
/// <para>
/// It reads no account: every answer is the same whatever the two contacts belong to (BP002-AC-56), the new contact's
/// assisted budget included, which is counted at the confirmation and never told here. The code is in no answer, and no
/// means changes.
/// </para>
/// </remarks>
internal sealed partial class RequestAssistedRecoveryHandler(
    ContactReader contacts,
    ITurnstileVerifier turnstile,
    ISignInCodeStore codes,
    IAssistedRequestStore requests,
    IMessageDelivery delivery,
    ILogger<RequestAssistedRecoveryHandler> logger)
{
    /// <summary>The path of the requester's page, which the code's message gives.</summary>
    public const string RequesterPath = "/assisted";

    /// <summary>Records an assisted request and sends its code.</summary>
    /// <param name="entry">What the operator entered.</param>
    /// <param name="operatorAccount">The operator's account, of the console's session.</param>
    /// <param name="client">The client's address, as the host's pipeline settled it, for Turnstile's verification.</param>
    /// <param name="settings">The messages' settings, whose origin the requester's page is on.</param>
    /// <param name="requestAborted">The request's cancellation, until the token is accepted.</param>
    /// <param name="hostStopped">The host's stop, from then on.</param>
    public async Task<RequestAssistedRecoveryAnswer> RequestAsync(
        AssistedEntry entry, Guid operatorAccount, IPAddress? client, MessageSettings settings, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(settings);

        var answer = await AnswerAsync(entry, operatorAccount, client, settings, requestAborted, hostStopped).ConfigureAwait(false);
        Came(logger, answer.GetType().Name);
        return answer;
    }

    private async Task<RequestAssistedRecoveryAnswer> AnswerAsync(
        AssistedEntry entry, Guid operatorAccount, IPAddress? client, MessageSettings settings, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        // Possibly held, its country having left the destination list since: no message is sent to it here.
        var former = contacts.ReadHeld(entry.FormerContact);
        if (former.IsFailure)
            return new RequestAssistedRecoveryAnswer.FormerContactNotUsable();
        var added = contacts.Read(entry.NewContact);
        if (added.IsFailure)
            return new RequestAssistedRecoveryAnswer.NewContactNotUsable();
        if (ReadName(entry.Requester) is not { } requester)
            return new RequestAssistedRecoveryAnswer.RequesterNotUsable();

        if (await turnstile.VerifyAsync(entry.TurnstileToken, RequestContactCodeHandler.NewContactCodeAction, client, requestAborted).ConfigureAwait(false)
                != TurnstileVerdict.Passed
            || await codes.AcceptTokenAsync(entry.TurnstileToken!, requestAborted).ConfigureAwait(false) != TokenAcceptance.Accepted)
        {
            return new RequestAssistedRecoveryAnswer.CheckFailed();
        }

        return await requests.RecordAsync(new AssistedRequest(former.Value, added.Value, requester, operatorAccount), hostStopped).ConfigureAwait(false) switch
        {
            CodeRecording.ContactRefused refused => new RequestAssistedRecoveryAnswer.TooManyRequests(refused.RetryAt),
            CodeRecording.CeilingReached reached => new RequestAssistedRecoveryAnswer.TooManyRequests(reached.RetryAt),
            CodeRecording.Recorded recorded => await SendAsync(added.Value, recorded, settings, hostStopped).ConfigureAwait(false),
            _ => throw new InvalidOperationException("An assisted request came to a recording the handler does not answer."),
        };
    }

    private async Task<RequestAssistedRecoveryAnswer> SendAsync(
        Contact added, CodeRecording.Recorded recorded, MessageSettings settings, CancellationToken hostStopped)
    {
        var page = RequesterPage.Create(settings.IdentityOrigin + RequesterPath, settings).Value;
        var sent = await delivery.SendAsync(added, Message.AssistedRequestCode(recorded.Code, page), hostStopped).ConfigureAwait(false);
        if (sent.IsSuccess)
            return new RequestAssistedRecoveryAnswer.Recorded();

        if (RequestSignInCodeHandler.IsDefinite(sent.Error))
            await codes.WithdrawAsync(added, recorded.Hash, hostStopped).ConfigureAwait(false);
        return new RequestAssistedRecoveryAnswer.NotSent();
    }

    /// <summary>The name as given, trimmed, or null when blank, too long, or holding a control character or a broken one.</summary>
    private static string? ReadName(string? text) =>
        text?.Trim() is { Length: > 0 and <= AssistedRequest.MaxRequesterLength } name
        && name.EnumerateRunes().All(rune => rune != Rune.ReplacementChar && !Rune.IsControl(rune))
            ? name
            : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Recording an assisted request came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}

/// <summary>What the operator entered, as received.</summary>
/// <param name="FormerContact">The former contact the person names.</param>
/// <param name="NewContact">The contact they want to use.</param>
/// <param name="Requester">Who asks, as they name themselves.</param>
/// <param name="TurnstileToken">The check page's token.</param>
internal sealed record AssistedEntry(string? FormerContact, string? NewContact, string? Requester, string? TurnstileToken)
{
    /// <summary>Never a contact, a name nor a token.</summary>
    public override string ToString() => nameof(AssistedEntry);
}

/// <summary>The console's answer to an assisted request.</summary>
internal abstract record RequestAssistedRecoveryAnswer
{
    private RequestAssistedRecoveryAnswer()
    {
    }

    /// <summary>The request is recorded and its code sent: the one outcome (BP002-AC-56).</summary>
    internal sealed record Recorded : RequestAssistedRecoveryAnswer;

    /// <summary>The former contact is neither a phone number nor an e-mail address.</summary>
    internal sealed record FormerContactNotUsable : RequestAssistedRecoveryAnswer;

    /// <summary>The new contact is neither a mobile number of the destination list nor an e-mail address.</summary>
    internal sealed record NewContactNotUsable : RequestAssistedRecoveryAnswer;

    /// <summary>The name of who asks is missing or not readable.</summary>
    internal sealed record RequesterNotUsable : RequestAssistedRecoveryAnswer;

    /// <summary>Turnstile refused the token, Siteverify failed, or the token was accepted before.</summary>
    internal sealed record CheckFailed : RequestAssistedRecoveryAnswer;

    /// <summary>A limit on code requests refuses: nothing recorded or sent.</summary>
    /// <param name="RetryAt">The latest end of the limits that refuse.</param>
    internal sealed record TooManyRequests(DateTimeOffset RetryAt) : RequestAssistedRecoveryAnswer;

    /// <summary>The provider did not take the code.</summary>
    internal sealed record NotSent : RequestAssistedRecoveryAnswer;
}
