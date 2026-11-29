using MicroKit.Domain.ValueObjects;
using MicroKit.Result;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// <c>{page}</c>, the address of the requester's page of an assisted recovery (contract.md section 7,
/// at most 40 characters): the identity service's anonymous page <c>/assisted</c>, where the
/// requester enters the new contact and the code the message carries (section 3.4).
/// </summary>
/// <remarks>
/// Accepted: the identity host's origin (<see cref="MessageSettings.IdentityOrigin"/>), the path
/// <c>/assisted</c>, no query and no fragment, written exactly in the canonical form it parses to (no
/// dot segment, default port, escaped character or upper-case host), at most 40 characters.
/// </remarks>
public sealed record RequesterPage : IValueObject
{
    /// <summary>The most characters of the page's address.</summary>
    public const int MaxLength = 40;

    private const string AssistedPath = "/assisted";

    private RequesterPage(string value) => Value = value;

    /// <summary>The page's address.</summary>
    public string Value { get; }

    /// <summary>Reads <paramref name="text"/> as the requester's page of the identity host <paramref name="settings"/> name.</summary>
    /// <returns>The page, or <see cref="MessageErrors.InvalidRequesterPage"/>.</returns>
    public static Result<RequesterPage> Create(string? text, MessageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.IsAddressOnOrigin(text, MaxLength, AssistedPath, withFragment: false))
            return MessageErrors.InvalidRequesterPage;

        return new RequesterPage(text);
    }

    /// <summary>The page's address.</summary>
    public override string ToString() => Value;
}
