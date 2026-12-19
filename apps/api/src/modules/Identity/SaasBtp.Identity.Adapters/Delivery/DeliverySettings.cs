using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The rules of the delivery's settings (#264; the maintainer's decisions of 2026-11-29), checked when
/// the host starts. Each rule names its settings, never a value.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>In Production, each group (<c>Messages</c>, <c>Delivery:Twilio</c>, <c>Delivery:Resend</c>) is
/// complete and valid (Done when 5).</item>
/// <item>Elsewhere, a group is either entirely unset, and the sends that need it fail as not
/// configured, or complete and valid: a group partly set, or with a value of the wrong form, refuses
/// the start in every environment.</item>
/// <item>A provider's base address is honoured only in Development, and only an <c>http</c> or
/// <c>https</c> origin on a loopback host; outside Development, a base address present at all
/// refuses the start. The providers' addresses are constants of the adapters.</item>
/// </list>
/// The forms are the providers' documentation's, read on 2026-11-29: an Account SID
/// <c>^AC[0-9a-fA-F]{32}$</c> (https://www.twilio.com/docs/messaging/api/message-resource); an API key
/// SID <c>^SK[0-9a-fA-F]{32}$</c> (https://www.twilio.com/docs/iam/api-keys/key-resource-v1, the page
/// read, dateModified 2026-09-21; https://www.twilio.com/docs/iam/keys/api-key-resource, the
/// maintainer's citation); an
/// alphanumeric sender ID "Limit the sender ID to 11 characters.", "Use uppercase and lowercase ASCII
/// letters, digits (0–9), and spaces.", "Include at least one alphabetic character"
/// (https://www.twilio.com/docs/trust-hub/registrations/alphanumeric-sender-id, dateModified
/// 2026-09-25); Resend's <c>from</c>, an address or <c>Name &lt;email@example.com&gt;</c>
/// (https://resend.com/docs/api-reference/emails/send-email).
/// <para>
/// The callbacks' two secrets (#265, ADR-ARCH-075) are optional in every environment and no part of their group: an
/// unset one only makes its endpoint refuse every callback. Their forms, read on 2026-12-18: Twilio's pages read
/// (https://www.twilio.com/docs/usage/security, dateModified 2026-10-14;
/// https://www.twilio.com/docs/usage/webhooks/webhooks-security, dateModified 2026-11-18) state none for the Auth
/// Token, so a configured text is accepted and nothing more is asked; Svix's, which signs Resend's webhooks
/// (https://docs.svix.com/receiving/verifying-payloads/how-manual), states the webhook secret's: "use the base64
/// portion of your signing secret (this is the part after the <c>whsec_</c> prefix) as the key", so the secret is
/// <c>whsec_</c> then base64 of at least one byte, with no bound on its length.
/// </para>
/// </remarks>
internal static partial class DeliverySettings
{
    public const string MessagesRule =
        "Messages:PlatformName, Messages:OperatorPhone, Messages:OperatorEmail and Messages:IdentityOrigin must be set, each as contract.md section 7 bounds it (the platform's name, at most 12 characters; the operator's phone number in E.164 and e-mail address; the identity host's https origin, at most 22, so that a stop link holds in 50), or, outside Production, all left unset.";

    public const string TwilioRule =
        "Delivery:Twilio:AccountSid (AC then 32 hexadecimal digits), Delivery:Twilio:ApiKeySid (SK then 32 hexadecimal digits), Delivery:Twilio:ApiKeySecret and Delivery:Twilio:SenderId (1 to 11 ASCII letters, digits and spaces, at least one letter) must be set, or, outside Production, all left unset.";

    public const string ResendRule =
        "Delivery:Resend:ApiKey and Delivery:Resend:From (an address of the sending domain, with or without a display name) must be set, or, outside Production, both left unset.";

    public const string AuthTokenRule =
        "Delivery:Twilio:AuthToken, when set, must be the account's Auth Token as Twilio gives it, without white space around and with no control character; it may be left unset.";

    public const string WebhookSecretRule =
        "Delivery:Resend:WebhookSecret, when set, must be the webhook's signing secret as Resend gives it, whsec_ then base64; it may be left unset.";

    /// <summary>The prefix of a webhook signing secret, before its base64 key (Svix, manual verification).</summary>
    public const string WebhookSecretPrefix = "whsec_";

    public const int MaxSenderIdLength = 11;

    /// <summary>Whether every value is null or empty.</summary>
    public static bool AllUnset(params string?[] values) => values.All(string.IsNullOrEmpty);

    /// <summary>The rule of a base address setting, naming it.</summary>
    public static string BaseAddressRule(string setting) =>
        $"{setting} is honoured only in Development, as an http or https address on a loopback host with no path, query or fragment; outside Development it must not be set.";

    public static bool IsValid(MessagesOptions options, string environment) =>
        options.IsUnset
            ? !IsProduction(environment)
            : MessageSettings.Create(options.PlatformName, options.OperatorPhone, options.OperatorEmail, options.IdentityOrigin).IsSuccess;

    public static bool IsValid(TwilioOptions options, string environment) =>
        options.IsUnset
            ? !IsProduction(environment)
            : AccountSid().IsMatch(options.AccountSid ?? "")
                && ApiKeySid().IsMatch(options.ApiKeySid ?? "")
                && IsConfiguredText(options.ApiKeySecret)
                && IsSenderId(options.SenderId);

    public static bool IsValid(ResendOptions options, string environment) =>
        options.IsUnset
            ? !IsProduction(environment)
            : IsConfiguredText(options.ApiKey) && IsFrom(options.From);

    /// <summary>Whether the Auth Token is unset, or a configured text: Twilio's pages read state no form for it.</summary>
    public static bool IsValidAuthToken(string? authToken) =>
        string.IsNullOrEmpty(authToken) || IsConfiguredText(authToken);

    /// <summary>Whether the webhook secret is unset, or <c>whsec_</c> then base64 of at least one byte.</summary>
    public static bool IsValidWebhookSecret(string? secret) =>
        string.IsNullOrEmpty(secret) || WebhookKeyOf(secret) is not null;

    /// <summary>The key of a webhook secret: the bytes its base64 part decodes to, or null when it is not of that form.</summary>
    public static byte[]? WebhookKeyOf(string? secret)
    {
        if (!IsConfiguredText(secret) || !secret!.StartsWith(WebhookSecretPrefix, StringComparison.Ordinal))
            return null;

        var encoded = secret[WebhookSecretPrefix.Length..];
        var key = new byte[(encoded.Length * 3 / 4) + 3];
        return Convert.TryFromBase64String(encoded, key, out var written) && written > 0 ? key[..written] : null;
    }

    /// <summary>
    /// Whether <paramref name="baseAddress"/> may be used: absent, or, in Development only, an
    /// <c>http</c> or <c>https</c> origin on a loopback host.
    /// </summary>
    public static bool IsValidBaseAddress(string? baseAddress, string environment)
    {
        if (baseAddress is null)
            return true;

        return IsDevelopment(environment)
            && Uri.TryCreate(baseAddress, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.UserInfo.Length == 0
            && uri.AbsolutePath == "/"
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0
            && IsLoopback(uri);
    }

    /// <summary>The base address a provider is reached at: its constant, or a Development loopback setting.</summary>
    public static Uri EndpointOf(string? baseAddress, Uri providerAddress) =>
        baseAddress is null ? providerAddress : new Uri(baseAddress, UriKind.Absolute);

    /// <summary>1 to 11 ASCII letters, digits and spaces, at least one letter: Twilio's form, and nothing more.</summary>
    public static bool IsSenderId(string? senderId) =>
        senderId is { Length: > 0 and <= MaxSenderIdLength }
        && senderId.All(c => char.IsAsciiLetterOrDigit(c) || c == ' ')
        && senderId.Any(char.IsAsciiLetter);

    /// <summary>Whether <paramref name="environment"/> is Production, ignoring case as <c>IHostEnvironment.IsProduction</c> does.</summary>
    public static bool IsProduction(string environment) =>
        string.Equals(environment, Environments.Production, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="environment"/> is Development, ignoring case as <c>IHostEnvironment.IsDevelopment</c> does.</summary>
    public static bool IsDevelopment(string environment) =>
        string.Equals(environment, Environments.Development, StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopback(Uri uri) =>
        string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    private static bool IsFrom(string? from) =>
        IsConfiguredText(from) && MailAddress.TryCreate(from, out var address) && address.Address.Length > 0;

    /// <summary>
    /// Set, without white space around, and holding no control, format (invisible) or line-breaking
    /// character, nor an unpaired surrogate: a value that would forge a header line or show nothing.
    /// </summary>
    private static bool IsConfiguredText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length != value.Length)
            return false;

        for (var i = 0; i < value.Length;)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var units) != OperationStatus.Done
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }

            i += units;
        }

        return true;
    }

    [GeneratedRegex(@"^AC[0-9a-fA-F]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AccountSid();

    [GeneratedRegex(@"^SK[0-9a-fA-F]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeySid();
}
