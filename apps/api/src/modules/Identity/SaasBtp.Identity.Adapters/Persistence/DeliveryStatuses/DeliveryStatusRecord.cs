using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;

/// <summary>
/// A delivery status a provider reported, in <c>identity.delivery_statuses</c> (contract.md §2 "Delivery statuses",
/// ADR-ARCH-045 decision 2, ADR-ARCH-075). Mapped so that the mapping test compares it with the script; written by
/// <see cref="DeliveryStatusStore"/>'s insert only, and read by nothing.
/// </summary>
internal sealed class DeliveryStatusRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The provider's channel, stored <c>sms</c> or <c>email</c>.</summary>
    public ContactKind Channel { get; set; }

    /// <summary>The provider's identifier of the message: Twilio's <c>sid</c>, Resend's <c>email_id</c>.</summary>
    public string ProviderMessageId { get; set; } = "";

    /// <summary>The status as the provider reports it: Twilio's <c>MessageStatus</c>, Resend's event type.</summary>
    public string Status { get; set; } = "";

    /// <summary>Twilio's <c>ErrorCode</c>, when its callback carries one.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>Resend's <c>svix-id</c>, which its retries keep; none for Twilio.</summary>
    public string? EventId { get; set; }

    /// <summary>Resend's <c>created_at</c>; none for Twilio.</summary>
    public DateTimeOffset? ReportedAt { get; set; }

    /// <summary>When the identity host recorded it.</summary>
    public DateTimeOffset ReceivedAt { get; set; }
}
