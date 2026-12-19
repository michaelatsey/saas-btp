using MicroKit.Result;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>
/// Sends a stop code to the contact of the notice a secret names (contract.md §3.3, <c>POST /stop/code</c>; BP002-R11;
/// ADR-ARCH-049 decision 3; #284).
/// </summary>
/// <remarks>
/// <para>
/// The one limit is the notice's own growing interval. Neither Turnstile, nor the day's ceiling, nor the contact's lock,
/// nor the client's address applies (ADR-ARCH-047 decision 4, ADR-ARCH-049 decision 3), and none of their services is a
/// port of this handler. Nothing here reads whether an account holds the contact (contract.md §4).
/// </para>
/// <para>
/// The code is saved, and committed, before it is sent. A definite refusal of the provider withdraws it; an unavailable
/// one keeps it, since it may have been sent. An accepted code's SMS is then counted in the day's notices
/// (<see cref="INoticeStopStore.RecordAcceptedCodeAsync"/>), and the person told it was sent whatever becomes of its count
/// (ADR-ARCH-080).
/// </para>
/// </remarks>
internal sealed class RequestStopCodeHandler(
    StopNotices notices,
    IRecoveryStopStore store,
    INoticeStopStore stops,
    ICodeHasher hasher,
    IMessageDelivery delivery,
    TimeProvider clock)
{
    /// <summary>How many codes a request draws at most: one, and one more when it repeats a code the notice holds.</summary>
    private const int Draws = 2;

    /// <summary>Draws a code; <see cref="SignInCode.Draw"/> unless a test sets it.</summary>
    internal Func<SignInCode> Draw { get; init; } = SignInCode.Draw;

    /// <summary>Sends a code for the notice <paramref name="secret"/> names.</summary>
    /// <param name="secret">The secret as received; null when missing.</param>
    /// <param name="hostStopped">The host's stop, never the request's: a client that leaves does not lose a saved code.</param>
    public async Task<StopPageAnswer> RequestAsync(string? secret, CancellationToken hostStopped)
    {
        var notice = await notices.FindAsync(secret, hostStopped).ConfigureAwait(false);
        if (notice is not { Pending: true })
            return StopPageAnswer.Of(notice);

        var issued = await store.InUnitOfWorkAsync(token => IssueAsync(notice, token), hostStopped).ConfigureAwait(false);
        return issued switch
        {
            null => await notices.ReadEndedAsync(secret, hostStopped).ConfigureAwait(false),
            { RefusedUntil: { } until } => new StopPageAnswer.TooSoon(until),
            _ => await SendAsync(notice, issued.Code!, issued.Hash!, hostStopped).ConfigureAwait(false),
        };
    }

    /// <summary>Under the notice, saves a new code or says when one may be asked; null when the recovery has ended.</summary>
    private async Task<Issued?> IssueAsync(StopNotice notice, CancellationToken cancellationToken)
    {
        if (await stops.HoldAsync(notice, cancellationToken).ConfigureAwait(false) is not { } stop)
            return null;

        var now = clock.GetUtcNow();
        if (stop.CodeRefusedUntil(now) is { } until)
            return new Issued(until, null, null);

        var code = DrawFor(stop);
        var hash = hasher.Hash(code.Value);
        await stops.SaveAsync(notice, stop.Issue(hash, now), cancellationToken).ConfigureAwait(false);
        return new Issued(null, code, hash);
    }

    /// <summary>
    /// A code that repeats none the notice holds, which would otherwise be answered for the one it repeats, as
    /// <see cref="Codes.Issue.IssueCodeHandler"/> draws a sign-in's.
    /// </summary>
    private SignInCode DrawFor(NoticeStop stop)
    {
        List<string> held = [.. stop.Replaced.Select(replaced => replaced.Hash)];
        if (stop.Live is { } live)
            held.Add(live.Hash);

        for (var draw = 1; draw <= Draws; draw++)
        {
            var code = Draw();
            if (!held.Exists(hash => hasher.Matches(hash, code.Value)))
                return code;
        }

        throw new InvalidOperationException("A drawn stop code repeated a code the notice holds twice in a row.");
    }

    private async Task<StopPageAnswer> SendAsync(StopNotice notice, SignInCode code, string hash, CancellationToken hostStopped)
    {
        var sent = await delivery.SendAsync(notice.Recipient, Message.StopCode(code), hostStopped).ConfigureAwait(false);
        if (sent.IsSuccess)
        {
            await stops.RecordAcceptedCodeAsync(notice, sent.Value, clock.GetUtcNow()).ConfigureAwait(false);
            return new StopPageAnswer.CodeSent();
        }

        if (IsDefinite(sent.Error))
            await store.InUnitOfWorkAsync(token => WithdrawAsync(notice, hash, token), hostStopped).ConfigureAwait(false);
        return new StopPageAnswer.CodeNotSent();
    }

    /// <summary>Withdraws the refused code, unless a later one has replaced it or the recovery has ended.</summary>
    private async Task<NoticeStop?> WithdrawAsync(StopNotice notice, string hash, CancellationToken cancellationToken)
    {
        if (await stops.HoldAsync(notice, cancellationToken).ConfigureAwait(false) is not { } stop)
            return null;

        var withdrawn = stop.Withdraw(hash);
        await stops.SaveAsync(notice, withdrawn, cancellationToken).ConfigureAwait(false);
        return withdrawn;
    }

    /// <summary>Whether the provider did not, or could not, send the message: the code was never delivered.</summary>
    private static bool IsDefinite(IError error) =>
        error.Code == DeliveryErrors.Refused.Code
        || error.Code == DeliveryErrors.OffDestinationList.Code
        || error.Code == DeliveryErrors.NotConfigured.Code;

    /// <summary>A code saved, or from when one may be.</summary>
    private sealed record Issued(DateTimeOffset? RefusedUntil, SignInCode? Code, string? Hash);
}
