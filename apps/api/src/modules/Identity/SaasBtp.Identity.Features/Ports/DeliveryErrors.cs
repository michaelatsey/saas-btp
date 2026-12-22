using MicroKit.Result;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>Why <see cref="IMessageDelivery"/> did not send a message.</summary>
internal static class DeliveryErrors
{
    /// <summary>
    /// An SMS to a phone number whose country is not on the destination list (ADR-ARCH-055 decision 2),
    /// refused before any request to the provider.
    /// </summary>
    public static readonly Error OffDestinationList = Error.BusinessRule(
        ErrorCode.From("IDENTITY.DELIVERY.OFF_DESTINATION_LIST"),
        "An SMS is sent only to a phone number of a country on the destination list.");

    /// <summary>
    /// A setting group the send needs is entirely unset (<c>Messages</c>, <c>Delivery:Twilio</c> or
    /// <c>Delivery:Resend</c>, possible outside Production only), or the destination list is missing
    /// or invalid. No request is made.
    /// </summary>
    public static readonly Error NotConfigured = Error.Unavailable(
        ErrorCode.From("IDENTITY.DELIVERY.NOT_CONFIGURED"),
        "The settings this channel needs are not configured.");

    /// <summary>
    /// The provider answered that it will not send the message: 400, 401, 403, 404, 405, 409, 410,
    /// 413, 415 or 422, or, for Twilio, 429, a request it did not process.
    /// </summary>
    public static readonly Error Refused = Error.External(
        ErrorCode.From("IDENTITY.DELIVERY.REFUSED"),
        "The provider refused the message.");

    /// <summary>
    /// Any other outcome: no answer, a timeout, a transport error, any other status (1xx, 3xx, which is
    /// never followed, 408, Resend's 429, other 4xx, 5xx), or a success whose identifier is missing or, for
    /// Twilio, not of its documented form. The provider may have sent the message all the same.
    /// </summary>
    public static readonly Error Unavailable = Error.Unavailable(
        ErrorCode.From("IDENTITY.DELIVERY.UNAVAILABLE"),
        "The provider could not be reached, or its answer could not be read.");
}
