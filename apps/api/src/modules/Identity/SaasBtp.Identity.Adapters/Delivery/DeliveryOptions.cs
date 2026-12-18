namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The configured placeholders of every message (contract.md section 7, <see cref="Domain.Messages.MessageSettings"/>):
/// <c>Messages__PlatformName</c>, <c>Messages__OperatorPhone</c>, <c>Messages__OperatorEmail</c> and
/// <c>Messages__IdentityOrigin</c>, settings of the identity host and not secrets.
/// </summary>
internal sealed class MessagesOptions
{
    public const string Section = "Messages";

    public string? PlatformName { get; set; }

    public string? OperatorPhone { get; set; }

    public string? OperatorEmail { get; set; }

    public string? IdentityOrigin { get; set; }

    /// <summary>Whether none of the four values is set.</summary>
    public bool IsUnset => DeliverySettings.AllUnset(PlatformName, OperatorPhone, OperatorEmail, IdentityOrigin);
}

/// <summary>
/// Twilio Programmable SMS (ADR-ARCH-045 decision 2), from the identity host's Doppler config
/// <c>saas-btp-identity</c>: <c>Delivery__Twilio__AccountSid</c>, <c>Delivery__Twilio__ApiKeySid</c>,
/// <c>Delivery__Twilio__ApiKeySecret</c> (a secret) and <c>Delivery__Twilio__SenderId</c>, the
/// pre-registered alphanumeric sender ID. <c>Delivery__Twilio__BaseAddress</c> is for tests only,
/// honoured in Development on a loopback host. <c>Delivery__Twilio__AuthToken</c>, a secret, the account's primary
/// Auth Token, verifies the delivery status callbacks and serves nothing else (#265, ADR-ARCH-075); it is optional and
/// no part of the group's completeness.
/// </summary>
internal sealed class TwilioOptions
{
    public const string Section = "Delivery:Twilio";

    public string? AccountSid { get; set; }

    public string? ApiKeySid { get; set; }

    public string? ApiKeySecret { get; set; }

    public string? SenderId { get; set; }

    public string? BaseAddress { get; set; }

    public string? AuthToken { get; set; }

    /// <summary>Whether none of the four values of the provider is set (neither the base address nor the Auth Token is one).</summary>
    public bool IsUnset => DeliverySettings.AllUnset(AccountSid, ApiKeySid, ApiKeySecret, SenderId);
}

/// <summary>
/// Resend (ADR-ARCH-045 decision 3), from the identity host's Doppler config <c>saas-btp-identity</c>:
/// <c>Delivery__Resend__ApiKey</c> (a secret) and <c>Delivery__Resend__From</c>, an address of the
/// verified sending domain, with or without a display name. <c>Delivery__Resend__BaseAddress</c> is
/// for tests only, honoured in Development on a loopback host. <c>Delivery__Resend__WebhookSecret</c>, a secret, the
/// signing secret of the webhook that reports the delivery statuses, verifies them and serves nothing else (#265,
/// ADR-ARCH-075); it is optional and no part of the group's completeness.
/// </summary>
internal sealed class ResendOptions
{
    public const string Section = "Delivery:Resend";

    public string? ApiKey { get; set; }

    public string? From { get; set; }

    public string? BaseAddress { get; set; }

    public string? WebhookSecret { get; set; }

    /// <summary>Whether none of the two values of the provider is set (neither the base address nor the webhook secret is one).</summary>
    public bool IsUnset => DeliverySettings.AllUnset(ApiKey, From);
}
