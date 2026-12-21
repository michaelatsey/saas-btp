using System.Text.RegularExpressions;
using MicroKit.Domain.Services;
using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// An SMS as it is sent, with the encoding its characters require and its segments; built by
/// <see cref="MessageRenderer"/> only, so that its count is always its text's.
/// </summary>
/// <remarks><see cref="ToString"/> does not print the text, which may carry a code or a stop link (contract.md section 6).</remarks>
public sealed record RenderedSms : IValueObject
{
    internal RenderedSms(string text, SmsCount count)
    {
        Text = text;
        Encoding = count.Encoding;
        Segments = count.Segments;
    }

    /// <summary>The text as it is sent.</summary>
    public string Text { get; }

    /// <summary>The encoding its characters require.</summary>
    public SmsEncoding Encoding { get; }

    /// <summary>The segments it is sent, and billed, in.</summary>
    public int Segments { get; }

    /// <summary>The encoding and the segments only.</summary>
    public override string ToString() => $"SMS {Encoding}, {Segments} segment(s)";
}

/// <summary>An e-mail as it is sent: its subject and its plain-text body.</summary>
/// <remarks><see cref="ToString"/> prints the subject only, which holds no value.</remarks>
public sealed record RenderedEmail : IValueObject
{
    internal RenderedEmail(string subject, string body)
    {
        Subject = subject;
        Body = body;
    }

    /// <summary>The subject.</summary>
    public string Subject { get; }

    /// <summary>The plain-text body.</summary>
    public string Body { get; }

    /// <summary>The subject only.</summary>
    public override string ToString() => $"E-mail « {Subject} »";
}

/// <summary>
/// Renders a <see cref="Message"/> as contract.md section 7 writes it, for SMS and e-mail, with the
/// configured placeholders of <see cref="MessageSettings"/>.
/// </summary>
/// <remarks>
/// <para>
/// The SMS is the kind's text, each placeholder replaced by its value. Its segments are counted on
/// the text rendered, with the encoding its characters require (<see cref="SmsSegments"/>): a text is
/// never changed or cut to fit. Section 7's counts hold for every message at the maximums it states,
/// in GSM-7's basic set; a contact or a configured value outside that set makes the SMS UCS-2 (or
/// longer, for an extension character), and its count is the one reported, as section 7 states for
/// such a value.
/// </para>
/// <para>
/// The e-mail has the kind's subject; its body is the SMS text, then, for a notice of a pending
/// recovery with the stop link (<see cref="MessageKind.RecoveryRequestedWithStopLink"/>,
/// <see cref="MessageKind.AssistedRecoveryRequested"/>), the sentence section 7 adds, then the
/// footer of its kind: <see cref="MessageTexts.CodeFooter"/> for a code message,
/// <see cref="MessageTexts.NoticeFooter"/> for every notice; paragraphs separated by a blank line.
/// Section 7 says only that such a notice "adds" the sentence; it is placed before the footer,
/// since section 7 says the footer "ends every notice".
/// </para>
/// <para>
/// A value is placed only where its placeholder appears. A text naming a placeholder no value fills,
/// or a message holding a value its text does not name, is a defect and throws
/// <see cref="InvalidOperationException"/>: the factories of <see cref="Message"/> never build one.
/// </para>
/// </remarks>
public sealed partial class MessageRenderer : IDomainService
{
    private const string Paragraph = "\n\n";

    private static readonly Dictionary<MessageKind, string> AdditionClauses = new()
    {
        [MessageKind.RecoveryRequestedWithStopLink] = ", ajoute {ajouts}",
        [MessageKind.RecoveryRequestedCancelOnly] = ", ajoute {ajouts}",
        [MessageKind.RecoveryTookEffect] = ", ajouté {ajouts}",
    };

    private readonly MessageSettings _settings;

    /// <summary>Creates the renderer of the given configured placeholders.</summary>
    public MessageRenderer(MessageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>Renders <paramref name="message"/> as an SMS.</summary>
    public RenderedSms Sms(Message message)
    {
        var text = SmsText(message);
        return new RenderedSms(text, SmsSegments.Count(text));
    }

    /// <summary>Renders <paramref name="message"/> as an e-mail.</summary>
    public RenderedEmail Email(Message message)
    {
        var body = SmsText(message);
        if (message.Kind is MessageKind.RecoveryRequestedWithStopLink or MessageKind.AssistedRecoveryRequested)
            body += Paragraph + MessageTexts.StopLinkSentence;

        var footer = message.Kind is MessageKind.Code or MessageKind.StopCode or MessageKind.AssistedRequestCode
            ? MessageTexts.CodeFooter
            : MessageTexts.NoticeFooter;
        body += Paragraph + Fill(footer, Configured());

        return new RenderedEmail(MessageTexts.Subject(message.Kind), body);
    }

    private string SmsText(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var template = MessageTexts.Sms(message.Kind);
        if (AdditionClauses.TryGetValue(message.Kind, out var clause) && !message.Values.ContainsKey("ajouts"))
            template = template.Replace(clause, string.Empty, StringComparison.Ordinal);

        var named = Placeholder().Matches(template).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var unnamed = message.Values.Keys.Where(k => !named.Contains(k)).ToList();
        if (unnamed.Count > 0)
            throw new InvalidOperationException($"A {message.Kind} message holds values its text does not name: {string.Join(", ", unnamed)}.");

        var values = Configured();
        foreach (var (name, value) in message.Values)
            values[name] = value;

        return Fill(template, values);
    }

    private Dictionary<string, string> Configured() => new(StringComparer.Ordinal)
    {
        ["nom"] = _settings.PlatformName,
        ["tél"] = _settings.OperatorPhone,
        ["e-mail"] = _settings.OperatorEmail,
    };

    private static string Fill(string template, Dictionary<string, string> values) =>
        Placeholder().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var value)
            ? value
            : throw new InvalidOperationException($"No value fills {{{m.Groups[1].Value}}}."));

    [GeneratedRegex(@"\{([^{}]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
