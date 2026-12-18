using MicroKit.Result;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Notices;

/// <summary>
/// The sends of the notices (#275, ADR-ARCH-055 decision 6, ADR-ARCH-066): each run of the scheduler gives
/// up the non-recovery notices still unsent 24 hours after their record, then claims the notices due, sends
/// each through the delivery port with no transaction open, and records what each send did. The send of a
/// committed change's notices runs the same calls and record through <see cref="ClaimRecordedAsync"/>.
/// </summary>
/// <remarks>
/// Each claim is checked again, in a unit of work of its own, just before its call
/// (<see cref="StillDueAsync"/>): a notice whose recovery ended, or whose 24 hours passed, while the calls
/// before it ran reaches no provider. A notice is sent outside every ceiling and check: no Turnstile token,
/// no daily code count. A run claims at most <see cref="NoticeStore.ClaimBatchSize"/> notices: 50 sends of
/// at most 10 s each (the delivery clients' timeout) take about 8 minutes at most, under the 15-minute
/// claim, so a full batch during a provider outage still records its failures before its claims lapse.
/// A stop-link notice is sent with the link of the secret its claim drew (ADR-ARCH-077); the link is in the message
/// given to the delivery port and nowhere else.
/// </remarks>
internal sealed partial class NoticeRetries(
    NoticeStore notices,
    ContactReader reader,
    IMessageDelivery delivery,
    IMessageSettingsSource settings,
    TimeProvider clock,
    ILogger<NoticeRetries> logger) : IScheduledCall<ClaimedNotice, AcceptedSend>, IScheduledCallCheck<ClaimedNotice>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ClaimedNotice>> ClaimAsync(CancellationToken cancellationToken)
    {
        var givenUp = await notices.GiveUpAsync(cancellationToken).ConfigureAwait(false);
        if (givenUp > 0)
            LogGivenUp(logger, givenUp);

        return await notices.ClaimDueAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Claims those of <paramref name="ids"/> still to send: the notices a committed change recorded.</summary>
    public Task<IReadOnlyList<ClaimedNotice>> ClaimRecordedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        notices.ClaimRecordedAsync(ids, cancellationToken);

    /// <inheritdoc />
    public Task<bool> StillDueAsync(ClaimedNotice claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return notices.StillDueAsync(claim.Id, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Any failure but the run's cancellation, a stored row the reader refuses and a stop link that cannot be built
    /// included, is a failed send: logged by the notice's identifier and kind, never by its recipient or its link.
    /// </remarks>
    public async Task<AcceptedSend?> CallAsync(ClaimedNotice claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        try
        {
            var to = reader.Restore(claim.RecipientKind, claim.RecipientValue, claim.RecipientNormalizedValue);
            var content = NoticeContent.Restore(claim.Kind, claim.Content);
            Message message;
            if (content.CarriesStopLink)
            {
                var link = StopLinkOf(claim);
                if (link.IsFailure)
                {
                    LogLinkNotBuilt(logger, claim.Id, claim.Kind, link.Error.Code);
                    return null;
                }

                message = content.ToMessage(link.Value);
            }
            else
            {
                message = content.ToMessage();
            }

            var answer = await delivery.SendAsync(to, message, cancellationToken).ConfigureAwait(false);
            if (answer.IsFailure)
            {
                LogSendFailed(logger, claim.Id, claim.Kind, answer.Error.Code);
                return null;
            }

            return new AcceptedSend(answer.Value, DailyCeilingStore.Now(clock));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One notice that cannot be sent holds back neither the others nor the record.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogSendThrew(logger, claim.Id, claim.Kind, exception.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The link of this send: the stop page of the configured identity host, the claim's secret in its fragment
    /// (ADR-ARCH-049 decision 3). Without the <c>Messages</c> settings there is no host to name.
    /// </summary>
    private Result<StopLink> StopLinkOf(ClaimedNotice claim)
    {
        if (settings.Settings is not { } configured || claim.StopSecret is not { } secret)
            return MessageErrors.InvalidStopLink;

        return StopLink.Create($"{configured.IdentityOrigin}/stop#{secret.Text}", configured);
    }

    /// <inheritdoc />
    public Task RecordAsync(IReadOnlyList<CallOutcome<ClaimedNotice, AcceptedSend>> outcomes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        return notices.RecordAsync([.. outcomes.Select(outcome => (outcome.Claim, outcome.Result))], cancellationToken);
    }

    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Warning,
        Message = "{Count} notices still unsent after 24 hours are no longer retried; the operator is alerted.")]
    private static partial void LogGivenUp(ILogger logger, int count);

    [LoggerMessage(
        EventId = 21,
        Level = LogLevel.Warning,
        Message = "The notice {NoticeId} ({Kind}) was not accepted ({Error}); it is sent again.")]
    private static partial void LogSendFailed(ILogger logger, Guid noticeId, MessageKind kind, string error);

    [LoggerMessage(
        EventId = 22,
        Level = LogLevel.Error,
        Message = "The notice {NoticeId} ({Kind}) could not be sent ({Exception}); it is sent again.")]
    private static partial void LogSendThrew(ILogger logger, Guid noticeId, MessageKind kind, string exception);

    [LoggerMessage(
        EventId = 24,
        Level = LogLevel.Error,
        Message = "The stop link of the notice {NoticeId} ({Kind}) could not be built ({Error}): check Messages:IdentityOrigin; the notice is sent again.")]
    private static partial void LogLinkNotBuilt(ILogger logger, Guid noticeId, MessageKind kind, string error);
}
