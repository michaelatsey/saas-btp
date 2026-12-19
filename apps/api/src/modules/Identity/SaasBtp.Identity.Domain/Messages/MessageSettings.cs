using System.Buffers;
using System.Globalization;
using System.Text;
using MicroKit.Domain.ValueObjects;
using MicroKit.Result;
using PhoneNumbers;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// The configured placeholders of every message (contract.md section 7): <c>{nom}</c>, the platform's
/// name, at most 12 characters; <c>{tél}</c> and <c>{e-mail}</c>, the operator's phone number in E.164,
/// at most 16 characters, and e-mail address, at most 25 (ADR-ARCH-050 decision 1: configuration of
/// the identity service, given in every notice); and the identity host's public origin, on which
/// the stop page and the requester's page are served (contract.md sections 3.3 and 3.4), so that no
/// message sends a person to another site's page.
/// </summary>
/// <remarks>
/// <para>
/// Each value is refused, never cut, when it is out of its bound or its format: a configured value
/// is the maintainer's, and a cut phone number or address would no longer reach the operator. None
/// has white space around it, nor a control, invisible or line-breaking character, which would
/// forge a line or show nothing. Its alphabet is not restricted, as section 7 restricts none: a
/// value outside GSM-7's basic set renders as it is, and the SMS is counted with the encoding its
/// characters require (<see cref="SmsSegments"/>), which may take it past the count section 7
/// states at its maximums in GSM-7. A character is a Unicode scalar value.
/// </para>
/// <para>
/// The phone number is one libphonenumber reads from its <c>+</c> and finds valid, of any type (the
/// operator may answer a fixed line), written exactly as its E.164 form. The address is one bare
/// address, read as a contact's is (<see cref="BareAddress"/>, ADR-ARCH-052 decision 3), whose domain
/// is RFC 5321's <c>Domain</c> (section 4.1.2, read on 2026-11-29 at
/// https://www.rfc-editor.org/rfc/rfc5321.html): <c>sub-domain *("." sub-domain)</c>, where
/// <c>sub-domain = Let-dig [Ldh-str]</c>, <c>Let-dig = ALPHA / DIGIT</c> and
/// <c>Ldh-str = *( ALPHA / DIGIT / "-" ) Let-dig</c>: each label of ASCII letters, digits and
/// hyphens, neither starting nor ending with a hyphen. MicroKit's <c>Email</c> does not check the
/// hyphens of a label, so <c>ops@-.ci</c> would pass it. That check is the operator address's
/// only: what a person's contact may be is unchanged.
/// </para>
/// <para>
/// The identity origin is an absolute <c>https</c> origin, scheme and host and any port that is not
/// the default, with no user information, path, query or fragment, written exactly in its
/// canonical form (<c>https://id.example.ci</c>), and at most <see cref="StopLink.MaxOriginLength"/>
/// characters: on a longer one no stop link fits its 50 (ADR-ARCH-077 decision 4). A <see cref="StopLink"/> or a
/// <see cref="RequesterPage"/> on any other origin is refused.
/// </para>
/// </remarks>
public sealed record MessageSettings : IValueObject
{
    /// <summary>The most characters of <c>{nom}</c>.</summary>
    public const int MaxPlatformNameLength = 12;

    /// <summary>The most characters of <c>{tél}</c>.</summary>
    public const int MaxOperatorPhoneLength = 16;

    /// <summary>The most characters of <c>{e-mail}</c>.</summary>
    public const int MaxOperatorEmailLength = 25;

    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    private MessageSettings(string platformName, string operatorPhone, string operatorEmail, string identityOrigin)
    {
        PlatformName = platformName;
        OperatorPhone = operatorPhone;
        OperatorEmail = operatorEmail;
        IdentityOrigin = identityOrigin;
    }

    /// <summary><c>{nom}</c>, the platform's name.</summary>
    public string PlatformName { get; }

    /// <summary><c>{tél}</c>, the operator's phone number in E.164.</summary>
    public string OperatorPhone { get; }

    /// <summary><c>{e-mail}</c>, the operator's e-mail address.</summary>
    public string OperatorEmail { get; }

    /// <summary>The identity host's public origin, <c>https://</c> and its host (and port).</summary>
    public string IdentityOrigin { get; }

    /// <summary>Reads the four configured values.</summary>
    /// <returns>The settings, or <see cref="MessageErrors.InvalidSettings"/>.</returns>
    public static Result<MessageSettings> Create(
        string? platformName, string? operatorPhone, string? operatorEmail, string? identityOrigin)
    {
        if (!IsConfiguredText(platformName, MaxPlatformNameLength)
            || !IsConfiguredText(operatorPhone, MaxOperatorPhoneLength) || !IsE164(operatorPhone)
            || !IsConfiguredText(operatorEmail, MaxOperatorEmailLength) || !IsOperatorAddress(operatorEmail)
            || !IsOrigin(identityOrigin))
        {
            return MessageErrors.InvalidSettings;
        }

        return new MessageSettings(platformName, operatorPhone, operatorEmail, identityOrigin);
    }

    /// <summary>
    /// Whether <paramref name="text"/> is an address on the identity origin, of at most
    /// <paramref name="maxLength"/> characters, written in its canonical form, the path given and
    /// the fragment (with its <c>#</c>) the only parts after the origin.
    /// </summary>
    internal bool IsAddressOnOrigin(
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? text, int maxLength, string path, bool withFragment)
    {
        if (!IsConfiguredText(text, maxLength)
            || text.Count(c => c == '#') != (withFragment ? 1 : 0)
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || !string.Equals(uri.AbsolutePath, path, StringComparison.Ordinal)
            || (withFragment ? uri.Fragment.Length < 2 : uri.Fragment.Length != 0))
        {
            return false;
        }

        return string.Equals(uri.GetLeftPart(UriPartial.Authority), IdentityOrigin, StringComparison.Ordinal)
            && string.Equals(text, uri.GetLeftPart(UriPartial.Path) + uri.Fragment, StringComparison.Ordinal);
    }

    private static bool IsOrigin([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? origin) =>
        IsConfiguredText(origin, StopLink.MaxOriginLength)
        && !origin.Contains('#', StringComparison.Ordinal)
        && Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="value"/> is set, of at most <paramref name="maxLength"/> characters,
    /// without white space around, and holds no control, format (invisible) or line-breaking
    /// character, nor an unpaired surrogate.
    /// </summary>
    private static bool IsConfiguredText([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length != value.Length)
            return false;

        var length = 0;
        for (var i = 0; i < value.Length; length++)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var units) != OperationStatus.Done
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }

            i += units;
        }

        return length <= maxLength;
    }


    private static bool IsE164(string phone)
    {
        if (phone[0] != '+')
            return false;

        try
        {
            var number = Phones.Parse(phone, null);
            return Phones.IsValidNumber(number)
                && string.Equals(Phones.Format(number, PhoneNumberFormat.E164), phone, StringComparison.Ordinal);
        }
        catch (NumberParseException)
        {
            return false;
        }
    }

    private static bool IsOperatorAddress(string address) =>
        BareAddress.Is(address)
        && address[(address.LastIndexOf('@') + 1)..].Split('.').All(IsSubDomain);

    /// <summary>RFC 5321's <c>sub-domain = Let-dig [Ldh-str]</c>.</summary>
    private static bool IsSubDomain(string label) =>
        label.Length > 0
        && char.IsAsciiLetterOrDigit(label[0])
        && char.IsAsciiLetterOrDigit(label[^1])
        && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
