using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Delivery;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The scheduler's job that alerts the operator when a route's daily count reaches 50 % and 100 % of its
/// ceiling (ADR-ARCH-055 decision 5, ADR-ARCH-062): each threshold a count statement marked reached and
/// not yet sent, of any day, is claimed, e-mailed to <c>Messages:OperatorEmail</c> through Resend, then
/// recorded sent; every alert due at each run, one that fails not holding back the others.
/// </summary>
/// <remarks>
/// <para>
/// No send is made inside a transaction (F2 of #269's diff review): the alerts due are claimed in a unit
/// of work of their own, which commits, then sent with no unit of work, then recorded in another
/// (<see cref="IScheduledCall{TClaim, TResult}"/>); no count row is locked, and no connection is in a transaction,
/// while Resend answers.
/// </para>
/// <para>
/// At least once: a send that fails has its claim cleared, and the next run sends it again; a send whose
/// record is lost stays claimed until its claim lapses (<see cref="DailyCountAlerts.ClaimLease"/>), and a
/// later run sends it again. Every send of one alert carries the same payload, built from the route, the
/// day and the threshold alone, under the same <c>Idempotency-Key</c>,
/// <c>ceiling-alert/&lt;route&gt;/&lt;day&gt;/&lt;threshold&gt;/&lt;payload digest&gt;</c>, which Resend answers
/// without sending again for 24 hours (https://resend.com/docs/dashboard/emails/idempotency-keys, read on
/// 2026-12-05): a duplicate is possible only after 24 hours of failed recording, or when the sender or
/// the operator address changes while an alert's record is lost, which changes the digest and so the
/// key (F3, F6). A late outcome of a lapsed claim records nothing over a newer run's claim (F7).
/// </para>
/// <para>
/// The e-mail is the alert. The threshold's Warning is a diagnostic record, logged by the code request
/// that reaches it (<see cref="DailyCeilingStore"/>), which may repeat after a rollback; this job logs
/// each send, and each failed one. With Resend or the
/// operator's address unset, possible outside Production only, nothing is claimed or sent: each run with
/// an alert due logs a Warning naming the setting, and the alert stays due. An alert is not a code: it is
/// not counted in any ceiling. No contact is ever logged.
/// </para>
/// </remarks>
internal sealed partial class DailyCeilingAlerts(
    DailyCountAlerts counts,
    ResendEmail email,
    IOptions<MessagesOptions> messages,
    ILogger<DailyCeilingAlerts> logger) : IScheduledCall<DueAlert, SentMessage>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DueAlert>> ClaimAsync(CancellationToken cancellationToken)
    {
        var resendSet = email.IsConfigured;
        if (resendSet && !string.IsNullOrWhiteSpace(messages.Value.OperatorEmail))
            return await counts.ClaimAsync(cancellationToken).ConfigureAwait(false);

        if (await counts.AnyDueAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!resendSet)
                LogResendUnset(logger);
            else
                LogOperatorUnset(logger);
        }

        return [];
    }

    /// <inheritdoc />
    public async Task<SentMessage?> CallAsync(DueAlert claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var route = CodeRouteConverter.ToToken(claim.Route);
        var day = CeilingAlert.DayText(claim.Day);
        var message = CeilingAlert.Of(claim.Route, claim.Day, claim.Threshold);
        var answer = await email
            .SendAsync(messages.Value.OperatorEmail!, message.Subject, message.Text, message.IdempotencyScope, cancellationToken)
            .ConfigureAwait(false);
        if (answer.Result.IsFailure)
        {
            LogSendFailed(logger, route, day, claim.Threshold, answer.Status);
            return null;
        }

        LogSent(logger, route, day, claim.Threshold);
        return answer.Result.Value;
    }

    /// <inheritdoc />
    public Task RecordAsync(IReadOnlyList<CallOutcome<DueAlert, SentMessage>> outcomes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        return counts.RecordAsync(outcomes.Select(outcome => (outcome.Claim, outcome.Succeeded)), cancellationToken);
    }

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "A daily ceiling alert is due but Delivery:Resend is not set: it is not sent, and stays due.")]
    private static partial void LogResendUnset(ILogger logger);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Warning,
        Message = "A daily ceiling alert is due but Messages:OperatorEmail is not set: it is not sent, and stays due.")]
    private static partial void LogOperatorUnset(ILogger logger);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "The daily ceiling alert of {Route} codes at {Threshold} % on {Day} was not sent (status {Status}); the next run sends it again.")]
    private static partial void LogSendFailed(ILogger logger, string route, string day, int threshold, int? status);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "The daily ceiling alert of {Route} codes at {Threshold} % on {Day} was sent to the operator.")]
    private static partial void LogSent(ILogger logger, string route, string day, int threshold);
}
