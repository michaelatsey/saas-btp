using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.OperatorConsole.Disputes;

/// <summary>
/// Records a dispute the operator enters (TSK-8; contract.md §3.4; BP002-AC-60; ADR-ARCH-050 decisions 2 and 3;
/// ADR-ARCH-081; #288): the notice named by the contact that received it, its subject and the <c>{date}</c> it shows, the
/// latest if several match, nothing recorded when none does. It reads the entry, then records through the store, and
/// writes nothing else: no means, no recovery, no session (contract.md §3.4: "The console cannot add, remove or
/// confirm a means, nor stop or speed up a recovery").
/// </summary>
internal sealed partial class RecordDisputeHandler(
    ContactReader contacts, IDisputeStore disputes, TimeProvider clock, ILogger<RecordDisputeHandler> logger)
{
    /// <summary>The form of the date the console's field posts: a minute, read in UTC.</summary>
    public const string DateFormat = "yyyy-MM-dd'T'HH:mm";

    public async Task<RecordDisputeAnswer> RecordAsync(DisputeEntryText entry, Guid operatorAccount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var answer = await AnswerAsync(entry, operatorAccount, cancellationToken).ConfigureAwait(false);
        Came(logger, answer.GetType().Name);
        return answer;
    }

    private async Task<RecordDisputeAnswer> AnswerAsync(DisputeEntryText entry, Guid operatorAccount, CancellationToken cancellationToken)
    {
        // A contact a notice was sent to, possibly no longer on the destination list: read as every held contact.
        var contact = contacts.ReadHeld(entry.Contact);
        if (contact.IsFailure)
            return new RecordDisputeAnswer.ContactNotUsable();
        if (DisputeSubjects.KindsOf(entry.Subject) is not { } kinds)
            return new RecordDisputeAnswer.SubjectNotUsable();
        // The first instant is no notice's date, and Message.DateOf refuses it.
        if (!DateTime.TryParseExact(entry.Date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
            || date == DateTime.MinValue)
            return new RecordDisputeAnswer.DateNotUsable();
        if (ReadReported(entry.Reported) is not { } reported)
            return new RecordDisputeAnswer.ReportedNotUsable();
        if (DisputePaths.Of(entry.Path) is not { } path)
            return new RecordDisputeAnswer.PathNotUsable();

        var shown = Message.DateOf(new DateTimeOffset(date, TimeSpan.Zero));
        var dispute = await disputes.RecordAsync(
            new DisputeEntry(contact.Value, kinds, shown, reported, path), operatorAccount, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return dispute is { } id ? new RecordDisputeAnswer.Recorded(id) : new RecordDisputeAnswer.NoNoticeMatches();
    }

    private static string? ReadReported(string? text) =>
        text?.Trim() is { Length: > 0 and <= DisputeEntry.MaxReportedLength } reported
        && reported.EnumerateRunes().All(rune => rune != Rune.ReplacementChar && (!Rune.IsControl(rune) || rune.Value is '\n' or '\r' or '\t'))
            ? reported
            : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Recording a dispute came to {Class}")]
    private static partial void Came(ILogger logger, string @class);
}

/// <summary>A dispute as the console posts it: each field as typed, read by <see cref="RecordDisputeHandler"/>.</summary>
/// <param name="Contact">The contact the notice was sent to.</param>
/// <param name="Subject">The notice's subject, one of <see cref="DisputeSubjects.All"/>.</param>
/// <param name="Date">The <c>{date}</c> the notice shows, as <see cref="RecordDisputeHandler.DateFormat"/> in UTC.</param>
/// <param name="Reported">What the person reported.</param>
/// <param name="Path">The path directed, one of <see cref="DisputePaths.Tokens"/>.</param>
internal sealed record DisputeEntryText(string? Contact, string? Subject, string? Date, string? Reported, string? Path)
{
    /// <summary>Not the fields: what the person reported names no one in a log.</summary>
    public override string ToString() => nameof(DisputeEntryText);
}

/// <summary>What recording a dispute came to.</summary>
internal abstract record RecordDisputeAnswer
{
    private RecordDisputeAnswer()
    {
    }

    /// <summary>Recorded, under its id.</summary>
    internal sealed record Recorded(Guid Dispute) : RecordDisputeAnswer;

    /// <summary>No notice of that contact, subject and date: nothing recorded.</summary>
    internal sealed record NoNoticeMatches : RecordDisputeAnswer;

    internal sealed record ContactNotUsable : RecordDisputeAnswer;

    internal sealed record SubjectNotUsable : RecordDisputeAnswer;

    internal sealed record DateNotUsable : RecordDisputeAnswer;

    internal sealed record ReportedNotUsable : RecordDisputeAnswer;

    internal sealed record PathNotUsable : RecordDisputeAnswer;
}

/// <summary>
/// The subjects a dispute names its notice by (ADR-ARCH-081): the distinct e-mail subjects of contract.md section 7's
/// notices, each once, each standing for the notice kinds it labels. « Récupération demandée » labels both kinds of a
/// requested recovery's notice.
/// </summary>
internal static class DisputeSubjects
{
    /// <summary>The kinds a notice is kept as: every message but the codes.</summary>
    public static readonly IReadOnlyList<MessageKind> NoticeKinds =
    [
        MessageKind.ContactAdded, MessageKind.ContactRemoved, MessageKind.ContactChanged,
        MessageKind.FactorRegistered, MessageKind.FactorReplaced, MessageKind.FactorRemoved,
        MessageKind.RecoveryRequestedWithStopLink, MessageKind.RecoveryRequestedCancelOnly, MessageKind.AssistedRecoveryRequested,
        MessageKind.RecoveryTookEffect, MessageKind.RecoveryStopped, MessageKind.RecoveryCancelled,
        MessageKind.RecoveryDidNotTakeEffect, MessageKind.AccountEnded,
    ];

    /// <summary>Each distinct subject, in the order of contract.md section 7, with the kinds it labels.</summary>
    public static readonly IReadOnlyList<(string Subject, IReadOnlyList<MessageKind> Kinds)> All =
    [
        .. NoticeKinds.GroupBy(MessageTexts.Subject, StringComparer.Ordinal)
            .Select(group => (group.Key, (IReadOnlyList<MessageKind>)[.. group])),
    ];

    /// <summary>The kinds <paramref name="subject"/> labels, or null for a text that is none of them.</summary>
    public static IReadOnlyList<MessageKind>? KindsOf(string? subject) =>
        All.FirstOrDefault(entry => string.Equals(entry.Subject, subject, StringComparison.Ordinal)).Kinds;
}

/// <summary>The paths a dispute directs to (TSK-8), as the console posts them.</summary>
internal static class DisputePaths
{
    /// <summary>Each path's token, in the order the console offers them.</summary>
    public static readonly IReadOnlyList<(string Token, DisputePath Path)> Tokens =
    [
        ("remove_contact", DisputePath.RemoveContact),
        ("self_service_recovery", DisputePath.SelfServiceRecovery),
        ("assisted_recovery", DisputePath.AssistedRecovery),
    ];

    /// <summary>The path of <paramref name="token"/>, or null.</summary>
    public static DisputePath? Of(string? token) =>
        Tokens.Where(entry => string.Equals(entry.Token, token, StringComparison.Ordinal)).Select(entry => (DisputePath?)entry.Path).FirstOrDefault();
}
