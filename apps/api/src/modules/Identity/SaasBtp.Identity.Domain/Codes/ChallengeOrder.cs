using System.Text;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Codes;

/// <summary>
/// The order in which one unit of work holds several code challenges (ADR-ARCH-057 decision 5 (b)): ascending
/// normalized value, compared byte-wise in UTF-8, as <c>collate "C"</c> sorts it (0012), never by UTF-16 code
/// units nor by the database's collation. <see cref="ICodeChallengeRepository"/> refuses a hold out of this order,
/// and an operation that proves several contacts holds their challenges in it.
/// </summary>
public static class ChallengeOrder
{
    /// <summary>Compares two normalized values by their UTF-8 bytes.</summary>
    /// <param name="x">A normalized value.</param>
    /// <param name="y">Another normalized value.</param>
    /// <returns>Less than zero when <paramref name="x"/> is held first, zero when they are equal, more than zero otherwise.</returns>
    public static int Compare(string x, string y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);

        return Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y));
    }

    /// <summary><paramref name="contacts"/> in the order their challenges are held, each normalized value once.</summary>
    /// <param name="contacts">The contacts, in any order.</param>
    /// <returns>The distinct contacts, ascending.</returns>
    public static IReadOnlyList<Contact> Of(IEnumerable<Contact> contacts)
    {
        ArgumentNullException.ThrowIfNull(contacts);

        return
        [
            .. contacts
                .DistinctBy(contact => contact.NormalizedValue, StringComparer.Ordinal)
                .Order(Comparer<Contact>.Create((x, y) => Compare(x.NormalizedValue, y.NormalizedValue))),
        ];
    }
}
