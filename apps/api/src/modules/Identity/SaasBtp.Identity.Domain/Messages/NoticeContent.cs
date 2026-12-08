using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// What a notice of contract.md section 7 says, as it is kept until it is sent (#275): its kind and the
/// value of each placeholder its text names, already masked, cut and formatted as <see cref="Message"/>
/// holds them, so that <see cref="ToMessage"/> renders again the text and footer of the message it was
/// taken from.
/// </summary>
/// <remarks>
/// <para>
/// It holds only the notices whose text carries no secret: a contact added, removed or replaced; the
/// factor registered, replaced or removed; a recovery requested (to a kept contact, which may only cancel
/// it), taking effect, stopped, cancelled or not taking effect; an account ended. Its values hold no
/// recorded contact (each one is masked), no code and no link. The two notices with the stop link, and the
/// codes, are refused: their send and their retry are not this value's.
/// </para>
/// <para>
/// Two contents are equal when their kind and their values are. <see cref="ToString"/> prints the kind
/// only, as <see cref="Message"/> does.
/// </para>
/// </remarks>
public sealed class NoticeContent : IValueObject, IEquatable<NoticeContent>
{
    private const string Addition = "ajouts";

    /// <summary>The names each kind's text takes, the configured ones excepted; <c>ajouts</c> may be absent where listed.</summary>
    private static readonly Dictionary<MessageKind, (string[] Names, bool Addition)> Shapes = new()
    {
        [MessageKind.ContactAdded] = (["contact", "date"], false),
        [MessageKind.ContactRemoved] = (["contact", "date"], false),
        [MessageKind.ContactChanged] = (["contact", "date"], false),
        [MessageKind.FactorRegistered] = (["date"], false),
        [MessageKind.FactorReplaced] = (["date"], false),
        [MessageKind.FactorRemoved] = (["date"], false),
        [MessageKind.RecoveryRequestedCancelOnly] = (["date", "échéance", "retraits"], true),
        [MessageKind.RecoveryTookEffect] = (["date", "retraits"], true),
        [MessageKind.RecoveryStopped] = (["date"], false),
        [MessageKind.RecoveryCancelled] = (["date"], false),
        [MessageKind.RecoveryDidNotTakeEffect] = (["date"], false),
        [MessageKind.AccountEnded] = (["contact", "date"], false),
    };

    private readonly SortedDictionary<string, string> _values;

    private NoticeContent(MessageKind kind, SortedDictionary<string, string> values)
    {
        Kind = kind;
        _values = values;
    }

    /// <summary>The kinds a notice content holds, in the order of <see cref="MessageKind"/>.</summary>
    public static IReadOnlyList<MessageKind> Kinds { get; } = [.. Shapes.Keys.Order()];

    /// <summary>The notice's kind, which gives its text, subject and footer.</summary>
    public MessageKind Kind { get; }

    /// <summary>The value of each placeholder the notice's text names, but the configured ones, by name.</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>The content of <paramref name="message"/>, a notice of one of <see cref="Kinds"/>.</summary>
    /// <exception cref="ArgumentException">The message is a code, or a notice with the stop link.</exception>
    public static NoticeContent Of(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!Shapes.ContainsKey(message.Kind))
            throw new ArgumentException($"A {message.Kind} message is not a notice kept to be sent.", nameof(message));

        return new NoticeContent(message.Kind, new SortedDictionary<string, string>(message.Values.ToDictionary(), StringComparer.Ordinal));
    }

    /// <summary>
    /// The content of a notice of <paramref name="kind"/> as it was kept: the values must be named exactly
    /// as that kind's text names them, each one not blank.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The kind is not one of <see cref="Kinds"/>, or the values' names are not the kind's: stored data
    /// <see cref="Of"/> never took.
    /// </exception>
    public static NoticeContent Restore(MessageKind kind, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!Shapes.TryGetValue(kind, out var shape))
            throw new InvalidOperationException($"A stored notice of kind {kind} is not a notice kept to be sent.");

        var expected = shape.Names.ToHashSet(StringComparer.Ordinal);
        var given = values.Keys.ToHashSet(StringComparer.Ordinal);
        if (shape.Addition)
            given.Remove(Addition);
        if (!given.SetEquals(expected) || values.Values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"A stored notice of kind {kind} does not hold the values its text names.");

        return new NoticeContent(kind, new SortedDictionary<string, string>(values.ToDictionary(), StringComparer.Ordinal));
    }

    /// <summary>The message this content was taken from, to be rendered for a contact's channel.</summary>
    public Message ToMessage() => Message.Restore(Kind, _values);

    /// <inheritdoc />
    public bool Equals(NoticeContent? other) =>
        other is not null
        && Kind == other.Kind
        && _values.Count == other._values.Count
        && _values.All(pair => other._values.TryGetValue(pair.Key, out var value) && string.Equals(pair.Value, value, StringComparison.Ordinal));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as NoticeContent);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        foreach (var (name, value) in _values)
        {
            hash.Add(name, StringComparer.Ordinal);
            hash.Add(value, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    /// <summary>The kind only: a notice's values are not printed.</summary>
    public override string ToString() => Kind.ToString();
}
