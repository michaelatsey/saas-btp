using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Delivery;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Notices;

/// <summary>
/// The two operator alerts of ADR-ARCH-055 decision 6, sent as ADR-ARCH-066 extends ADR-ARCH-062: a
/// notice given up after 24 hours, and a UTC day whose SMS notices went above
/// <see cref="NoticeStore.DailySmsThreshold"/>. Each is e-mailed to <c>Messages:OperatorEmail</c> through
/// Resend, at least once, under an idempotency key of the alert and the digest of its exact payload; with
/// Resend or that address unset (outside Production), each run with an alert due logs a Warning naming the
/// setting, and the alert stays due.
/// </summary>
internal sealed partial class NoticeAlerts(
    NoticeStore notices,
    ResendEmail email,
    IOptions<MessagesOptions> messages,
    ILogger<NoticeAlerts> logger) : IScheduledCall<DueNoticeAlert, SentMessage>, IScheduledCallCheck<DueNoticeAlert>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DueNoticeAlert>> ClaimAsync(CancellationToken cancellationToken)
    {
        var resendSet = email.IsConfigured;
        if (resendSet && !string.IsNullOrWhiteSpace(messages.Value.OperatorEmail))
            return await notices.ClaimAlertsAsync(cancellationToken).ConfigureAwait(false);

        if (await notices.AnyAlertDueAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!resendSet)
                LogResendUnset(logger);
            else
                LogOperatorUnset(logger);
        }

        return [];
    }

    /// <inheritdoc />
    /// <remarks>
    /// A notice's alert is checked again just before its send: once a late acceptance of its notice was
    /// recorded, during the run's earlier sends included, it is not sent (ADR-ARCH-066 decision 3). A day's
    /// alert is always still due: its count never goes back under the threshold.
    /// </remarks>
    public Task<bool> StillDueAsync(DueNoticeAlert claim, CancellationToken cancellationToken) => claim switch
    {
        GivenUpNoticeAlert notice => notices.AlertStillDueAsync(notice.NoticeId, notice.ClaimedUntil, cancellationToken),
        null => throw new ArgumentNullException(nameof(claim)),
        _ => Task.FromResult(true),
    };

    /// <inheritdoc />
    public async Task<SentMessage?> CallAsync(DueNoticeAlert claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var alert = NoticeAlert.Of(claim);
        var answer = await email
            .SendAsync(messages.Value.OperatorEmail!, alert.Subject, alert.Text, alert.IdempotencyScope, cancellationToken)
            .ConfigureAwait(false);
        if (answer.Result.IsFailure)
        {
            LogSendFailed(logger, alert.IdempotencyScope, answer.Status);
            return null;
        }

        LogSent(logger, alert.IdempotencyScope);
        return answer.Result.Value;
    }

    /// <inheritdoc />
    public Task RecordAsync(IReadOnlyList<CallOutcome<DueNoticeAlert, SentMessage>> outcomes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        return notices.RecordAlertsAsync([.. outcomes.Select(outcome => (outcome.Claim, outcome.Succeeded))], cancellationToken);
    }

    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Warning,
        Message = "A notice alert is due but Delivery:Resend is not set: it is not sent, and stays due.")]
    private static partial void LogResendUnset(ILogger logger);

    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "A notice alert is due but Messages:OperatorEmail is not set: it is not sent, and stays due.")]
    private static partial void LogOperatorUnset(ILogger logger);

    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Warning,
        Message = "The notice alert {Alert} was not sent (status {Status}); the next run sends it again.")]
    private static partial void LogSendFailed(ILogger logger, string alert, int? status);

    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Information,
        Message = "The notice alert {Alert} was sent to the operator.")]
    private static partial void LogSent(ILogger logger, string alert);
}

/// <summary>
/// The text of a notice alert (ADR-ARCH-066): fixed, in French, naming the notice's kind, its channel and
/// the date of its change, or the day and the threshold it went above, as the day's row recorded it, so that a
/// later change of the constant changes no alert already due; never a recipient, an account or a code.
/// </summary>
internal sealed record NoticeAlert(string Subject, string Text, string IdempotencyScope)
{
    /// <summary>The alert of <paramref name="due"/>.</summary>
    public static NoticeAlert Of(DueNoticeAlert due) => due switch
    {
        GivenUpNoticeAlert notice => GivenUp(notice),
        VolumeNoticeAlert volume => Volume(volume.Day, volume.Threshold),
        _ => throw new ArgumentOutOfRangeException(nameof(due), due.GetType().Name, null),
    };

    private static NoticeAlert GivenUp(GivenUpNoticeAlert notice)
    {
        var name = MessageTexts.Subject(notice.Kind);
        var by = notice.Channel switch
        {
            ContactKind.Phone => "par SMS",
            ContactKind.Email => "par e-mail",
            _ => throw new ArgumentOutOfRangeException(nameof(notice), notice.Channel, null),
        };
        var at = notice.EventAt.UtcDateTime;
        var id = notice.NoticeId.ToString("D");
        return new NoticeAlert(
            $"Avis non envoyé en 24 heures : {name}",
            $"L'avis « {name} » {by} d'un changement du {at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} "
            + $"à {at.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC n'a pas été accepté par le fournisseur en "
            + $"24 heures : il n'est plus renvoyé.\n\nIdentifiant de l'avis : {id}.",
            $"notice-alert/{id}");
    }

    private static NoticeAlert Volume(DateOnly day, int crossed)
    {
        var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var threshold = crossed.ToString(CultureInfo.InvariantCulture);
        return new NoticeAlert(
            $"Avis : plus de {threshold} SMS le {date}",
            $"Les avis ont dépassé {threshold} SMS acceptés le {date} (UTC). Leur envoi continue : aucun avis "
            + "n'est arrêté ni retardé par ce seuil.",
            $"notice-volume-alert/{date}");
    }
}
