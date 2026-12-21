using System.Globalization;
using System.Text;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// One message of contract.md section 7, before it is rendered: its kind and the value of each
/// placeholder its text names, already masked, bounded and formatted. It is built only by the
/// factory of its kind, which takes exactly the values that kind's text names, so that no message
/// carries a value its text does not name; <see cref="MessageRenderer"/> checks it again.
/// </summary>
/// <remarks>
/// <para>
/// <c>{contact}</c> and the items of <c>{retraits}</c> and <c>{ajouts}</c> are
/// <see cref="MaskedContact"/>s: a recorded contact is never placed in a text. <c>{retraits}</c> and
/// <c>{ajouts}</c> are cut to 50 characters, the first 47 then <c>...</c>; a character is a Unicode
/// scalar value, so a cut never splits a surrogate pair. <c>{ajouts}</c> is one added contact, at
/// most 25 characters once masked, so its cut never applies; it is applied all the same, as section
/// 7 states it for both. Without an addition, the clause <c>, ajoute {ajouts}</c> or
/// <c>, ajouté {ajouts}</c> is left out of the text (section 7).
/// </para>
/// <para>
/// <c>{date}</c> and <c>{échéance}</c> are the instant at offset zero, <c>JJ/MM/AAAA à HH:MM GMT</c>,
/// 22 characters. <c>{code}</c> is the code's 8 digits. <c>{page}</c> is a <see cref="RequesterPage"/>
/// and <c>{lien}</c> a <see cref="StopLink"/>.
/// </para>
/// <para>
/// <see cref="ToString"/> prints the kind only: a message may carry a code or a stop link, which are
/// never written to a log (contract.md section 6).
/// </para>
/// </remarks>
public sealed class Message
{
    /// <summary>The most characters of <c>{retraits}</c> and <c>{ajouts}</c>.</summary>
    public const int MaxListLength = 50;

    private const string Cut = "...";

    // The quoted literals: unquoted, the M of GMT would be read as the month.
    private const string DateFormat = "dd'/'MM'/'yyyy 'à' HH':'mm 'GMT'";

    private Message(MessageKind kind, Dictionary<string, string> values)
    {
        Kind = kind;
        Values = values;
    }

    /// <summary>The message's kind, which gives its text, subject and footer.</summary>
    public MessageKind Kind { get; }

    /// <summary>The value of each placeholder the message's text names, but the configured ones.</summary>
    internal IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>The sign-in code, or any code proving a contact.</summary>
    public static Message Code(SignInCode code) => New(MessageKind.Code, ("code", CodeOf(code)));

    /// <summary>The code that stops a recovery.</summary>
    public static Message StopCode(SignInCode code) => New(MessageKind.StopCode, ("code", CodeOf(code)));

    /// <summary>A contact was added, at <paramref name="at"/>.</summary>
    public static Message ContactAdded(Contact contact, DateTimeOffset at) =>
        New(MessageKind.ContactAdded, ("contact", Masked(contact)), ("date", DateOf(at)));

    /// <summary>A contact was removed, at <paramref name="at"/>.</summary>
    public static Message ContactRemoved(Contact contact, DateTimeOffset at) =>
        New(MessageKind.ContactRemoved, ("contact", Masked(contact)), ("date", DateOf(at)));

    /// <summary>A contact was replaced, at <paramref name="at"/>.</summary>
    public static Message ContactChanged(Contact contact, DateTimeOffset at) =>
        New(MessageKind.ContactChanged, ("contact", Masked(contact)), ("date", DateOf(at)));

    /// <summary>The factor was registered, at <paramref name="at"/>.</summary>
    public static Message FactorRegistered(DateTimeOffset at) => New(MessageKind.FactorRegistered, ("date", DateOf(at)));

    /// <summary>The factor was replaced, at <paramref name="at"/>.</summary>
    public static Message FactorReplaced(DateTimeOffset at) => New(MessageKind.FactorReplaced, ("date", DateOf(at)));

    /// <summary>The factor was removed, at <paramref name="at"/>.</summary>
    public static Message FactorRemoved(DateTimeOffset at) => New(MessageKind.FactorRemoved, ("date", DateOf(at)));

    /// <summary>A recovery was requested, sent with the stop link.</summary>
    /// <param name="requestedAt">When it was requested.</param>
    /// <param name="effectiveAt">When it takes effect unless stopped.</param>
    /// <param name="removals">What it removes.</param>
    /// <param name="added">The contact it adds, if any.</param>
    /// <param name="link">The stop link of this notice and contact.</param>
    public static Message RecoveryRequestedWithStopLink(
        DateTimeOffset requestedAt, DateTimeOffset effectiveAt, Removals removals, Contact? added, StopLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return New(
            MessageKind.RecoveryRequestedWithStopLink,
            [("date", DateOf(requestedAt)), ("échéance", DateOf(effectiveAt)), ("retraits", ListOf(removals)), .. Addition(added), ("lien", link.Value)]);
    }

    /// <summary>A recovery was requested, sent to another kept contact, which may only cancel it.</summary>
    public static Message RecoveryRequestedCancelOnly(
        DateTimeOffset requestedAt, DateTimeOffset effectiveAt, Removals removals, Contact? added) =>
        New(
            MessageKind.RecoveryRequestedCancelOnly,
            [("date", DateOf(requestedAt)), ("échéance", DateOf(effectiveAt)), ("retraits", ListOf(removals)), .. Addition(added)]);

    /// <summary>An assisted recovery was requested, sent to every former contact with the stop link.</summary>
    public static Message AssistedRecoveryRequested(DateTimeOffset requestedAt, DateTimeOffset effectiveAt, StopLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return New(
            MessageKind.AssistedRecoveryRequested,
            ("date", DateOf(requestedAt)), ("échéance", DateOf(effectiveAt)), ("lien", link.Value));
    }

    /// <summary>A recovery requested at <paramref name="requestedAt"/> took effect.</summary>
    public static Message RecoveryTookEffect(DateTimeOffset requestedAt, Removals removals, Contact? added) =>
        New(MessageKind.RecoveryTookEffect, [("date", DateOf(requestedAt)), ("retraits", ListOf(removals)), .. Addition(added)]);

    /// <summary>A recovery requested at <paramref name="requestedAt"/> was stopped.</summary>
    public static Message RecoveryStopped(DateTimeOffset requestedAt) => New(MessageKind.RecoveryStopped, ("date", DateOf(requestedAt)));

    /// <summary>A recovery requested at <paramref name="requestedAt"/> was cancelled by its requester.</summary>
    public static Message RecoveryCancelled(DateTimeOffset requestedAt) => New(MessageKind.RecoveryCancelled, ("date", DateOf(requestedAt)));

    /// <summary>A recovery requested at <paramref name="requestedAt"/> did not take effect (BP002-R14).</summary>
    public static Message RecoveryDidNotTakeEffect(DateTimeOffset requestedAt) =>
        New(MessageKind.RecoveryDidNotTakeEffect, ("date", DateOf(requestedAt)));

    /// <summary>The account created with <paramref name="contact"/> was ended at <paramref name="at"/> (BP002-R14).</summary>
    public static Message AccountEnded(Contact contact, DateTimeOffset at) =>
        New(MessageKind.AccountEnded, ("contact", Masked(contact)), ("date", DateOf(at)));

    /// <summary>The assisted request's code, sent to the new contact with the requester's page.</summary>
    /// <param name="code">The code.</param>
    /// <param name="page">The address of the requester's page (contract.md section 3.4).</param>
    public static Message AssistedRequestCode(SignInCode code, RequesterPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return New(MessageKind.AssistedRequestCode, ("code", CodeOf(code)), ("page", page.Value));
    }

    /// <summary>The kind only: a message's values are not printed.</summary>
    public override string ToString() => Kind.ToString();

    /// <summary>
    /// The message of <paramref name="kind"/> holding <paramref name="values"/> as they were taken from a
    /// message of that kind: only <see cref="NoticeContent"/> calls it, once it has checked the kind and the
    /// names of the values (#275).
    /// </summary>
    internal static Message Restore(MessageKind kind, IReadOnlyDictionary<string, string> values) =>
        new(kind, values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal));

    private static Message New(MessageKind kind, params (string Name, string Value)[] values) =>
        new(kind, values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal));

    private static string CodeOf(SignInCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Value;
    }

    private static string Masked(Contact contact) => MaskedContact.Of(contact).Value;

    private static string ListOf(Removals removals)
    {
        ArgumentNullException.ThrowIfNull(removals);
        return CutTo50(removals.Text);
    }

    private static (string, string)[] Addition(Contact? added) =>
        added is null ? [] : [("ajouts", CutTo50(Masked(added)))];

    /// <summary>The text, or its first 47 characters then <c>...</c> when it holds more than 50.</summary>
    private static string CutTo50(string text)
    {
        var runes = text.EnumerateRunes().ToArray();
        if (runes.Length <= MaxListLength)
            return text;

        var kept = new StringBuilder();
        foreach (var rune in runes.AsSpan(0, MaxListLength - Cut.Length))
            kept.Append(rune.ToString());

        return kept.Append(Cut).ToString();
    }

    /// <summary>An instant as every message shows it, <c>{date}</c> (contract.md section 7): its UTC minute, in GMT.</summary>
    public static string DateOf(DateTimeOffset at)
    {
        if (at == default)
            throw new ArgumentOutOfRangeException(nameof(at), at, "An instant cannot be default(DateTimeOffset).");

        return at.ToUniversalTime().ToString(DateFormat, CultureInfo.InvariantCulture);
    }
}
