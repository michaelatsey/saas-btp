using MicroKit.Domain.ValueObjects;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// What a recovery removes, <c>{retraits}</c> (contract.md section 7): its contacts, masked, in the
/// order given, then <c>codes de secours</c> when it removes the factor, joined by <c>, </c>.
/// </summary>
/// <remarks>
/// Section 7 writes the factor's item « codes de secours »: the guillemets are the contract's
/// quotation, as for its subjects, and are not rendered; they are outside GSM-7, the set section 7
/// writes its texts in.
/// </remarks>
public sealed record Removals : IValueObject
{
    /// <summary>The factor's item.</summary>
    public const string Factor = "codes de secours";

    private readonly MaskedContact[] _contacts;

    private Removals(MaskedContact[] contacts, bool factorRemoved)
    {
        _contacts = contacts;
        FactorRemoved = factorRemoved;
    }

    /// <summary>Whether the recovery removes the factor.</summary>
    public bool FactorRemoved { get; }

    /// <summary>What a recovery removes: at least one contact, or the factor.</summary>
    /// <param name="contacts">The contacts removed, in the order they are listed.</param>
    /// <param name="factorRemoved">Whether the factor is removed too.</param>
    /// <exception cref="ArgumentException">Nothing is removed.</exception>
    public static Removals Of(IEnumerable<Contact> contacts, bool factorRemoved)
    {
        ArgumentNullException.ThrowIfNull(contacts);

        var masked = contacts.Select(MaskedContact.Of).ToArray();
        if (masked.Length == 0 && !factorRemoved)
            throw new ArgumentException("A recovery removes at least one contact or the factor.", nameof(contacts));

        return new Removals(masked, factorRemoved);
    }

    /// <summary>The items joined, before the cut of section 7.</summary>
    internal string Text =>
        string.Join(", ", _contacts.Select(c => c.Value).Concat(FactorRemoved ? [Factor] : []));

    /// <inheritdoc />
    public bool Equals(Removals? other) =>
        other is not null && FactorRemoved == other.FactorRemoved && _contacts.SequenceEqual(other._contacts);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(FactorRemoved);
        foreach (var contact in _contacts)
            hash.Add(contact);
        return hash.ToHashCode();
    }

    /// <summary>The items, masked.</summary>
    public override string ToString() => Text;
}
