using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The paths at which the identity host receives its providers' delivery statuses (#265, ADR-ARCH-075), one per
/// channel, so that no provider is named outside the Adapters (ADR-ARCH-045 decision 1): unversioned, anonymous and
/// absent from the OpenAPI document (ADR-ARCH-057 decisions 3 and 9).
/// </summary>
internal static class DeliveryCallbackPaths
{
    /// <summary>The SMS provider's callbacks.</summary>
    public const string Sms = "/delivery-statuses/sms";

    /// <summary>The e-mail provider's callbacks.</summary>
    public const string Email = "/delivery-statuses/email";

    /// <summary>The path of <paramref name="channel"/>'s callbacks.</summary>
    public static string Of(ContactKind channel) => channel switch
    {
        ContactKind.Phone => Sms,
        ContactKind.Email => Email,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, null),
    };
}

/// <summary>
/// A provider's callback as the endpoint received it, with no ASP.NET Core type (ADR-ARCH-034 decision 7): its
/// channel, its raw query string, its content type, its headers and its body's bytes, unchanged, since a signature
/// covers them as they were sent.
/// </summary>
/// <param name="Channel">The channel whose path received it.</param>
/// <param name="Query">The query string as received, escaped, with its leading <c>?</c>, or empty.</param>
/// <param name="ContentType">The <c>Content-Type</c> header, if any.</param>
/// <param name="Headers">Every header, by name compared ignoring case, each with its values as received.</param>
/// <param name="Body">The body's bytes.</param>
internal sealed record DeliveryCallback(
    ContactKind Channel,
    string Query,
    string? ContentType,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Headers,
    byte[] Body);

/// <summary>A delivery status, as a provider reported it and with nothing a provider names (contract.md §2).</summary>
/// <param name="Channel">The provider's channel.</param>
/// <param name="ProviderMessageId">The provider's identifier of the message, which a notice's send keeps.</param>
/// <param name="Status">The status as the provider reports it.</param>
/// <param name="ErrorCode">The provider's error code, if it gives one.</param>
/// <param name="EventId">The provider's identifier of the report, which its retries keep, if it gives one.</param>
/// <param name="ReportedAt">When the provider says it happened, if it says so.</param>
internal sealed record DeliveryStatus(
    ContactKind Channel,
    string ProviderMessageId,
    string Status,
    string? ErrorCode,
    string? EventId,
    DateTimeOffset? ReportedAt);

/// <summary>What a provider's callback is, once read: a closed set.</summary>
internal abstract record CallbackVerdict
{
    private CallbackVerdict()
    {
    }

    /// <summary>
    /// Not authenticated as the provider documents: its secret unset, a signature missing, wrong or stale, or a
    /// request not of the provider's form. Nothing is recorded.
    /// </summary>
    public sealed record Refused : CallbackVerdict;

    /// <summary>Signed, but holding no status of the provider's form. Nothing is recorded.</summary>
    public sealed record Malformed : CallbackVerdict;

    /// <summary>Signed, but an event that is no message's status. Nothing is recorded.</summary>
    public sealed record Ignored : CallbackVerdict;

    /// <summary>Signed, and reporting <paramref name="Status"/>.</summary>
    /// <param name="Status">The status reported.</param>
    public sealed record Reported(DeliveryStatus Status) : CallbackVerdict;
}

/// <summary>
/// The providers' callbacks (#265, ADR-ARCH-075): each verified as its provider documents and read into a
/// <see cref="CallbackVerdict"/>. Its implementation, in the module's Adapters, is the only code that knows a provider
/// (ADR-ARCH-045 decision 1). It reads no database and never throws for a callback's content.
/// </summary>
internal interface IDeliveryCallbacks
{
    /// <summary>Verifies and reads <paramref name="callback"/>.</summary>
    /// <param name="callback">The callback as received.</param>
    /// <returns>The verdict.</returns>
    CallbackVerdict Read(DeliveryCallback callback);
}
