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
    /// <summary>Whether MicroKit.Domain's <see cref="Email"/> accepts <paramref name="text"/>.</summary>
    internal static bool Is(string text)
    {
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
