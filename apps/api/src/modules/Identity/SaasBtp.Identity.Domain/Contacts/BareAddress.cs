using MicroKit.Domain.Exceptions;
using Email = MicroKit.Domain.ValueObjects.Common.Email;

namespace SaasBtp.Identity.Domain.Contacts;

/// <summary>
/// The one test of whether a text is one bare e-mail address, as MicroKit.Domain's
/// <see cref="Email"/> defines it: the reading of a contact (<see cref="ContactReader"/>, ADR-ARCH-052
/// decision 3) and of the operator's configured address (<c>MessageSettings</c>) both use it, so
/// that the two never drift apart. <see cref="Email"/> is built only to validate; its lower-cased
/// value is not used.
/// </summary>
internal static class BareAddress
{
    /// <summary>
    /// The longest address, in UTF-16 code units as entered (ADR-ARCH-067): RFC 5321 section 4.5.3.1.3's
    /// 256 octets for a path, less its angle brackets. A code unit is at least one octet of UTF-8, so
    /// a longer text is certainly over the standard's limit.
    /// </summary>
    internal const int MaxLength = 254;

    /// <summary>
    /// Whether <paramref name="text"/> is at most <see cref="MaxLength"/> long and MicroKit.Domain's
    /// <see cref="Email"/> accepts it. The length is checked first: <see cref="Email"/> measures the
    /// address once composed, and composing a long crafted text is costly (ADR-ARCH-067).
    /// </summary>
    internal static bool Is(string text)
    {
        if (text.Length > MaxLength)
            return false;

        try
        {
            _ = new Email(text);
            return true;
        }
        catch (DomainException)
        {
            return false;
        }
    }
}
