using MicroKit.Result;
using Microsoft.Extensions.Logging;
using PhoneNumbers;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The delivery port's implementation (ADR-ARCH-045 decision 1): a message goes to the adapter of its
/// contact's kind, a phone number by SMS (<see cref="TwilioSms"/>), an e-mail address by e-mail
/// (<see cref="ResendEmail"/>), rendered by <see cref="MessageRenderer"/> (contract.md section 7).
/// </summary>
/// <remarks>
/// <para>
/// Before any request, in this order: the message settings (<c>Messages</c>) must be set; for an SMS,
/// the number's country must be on the destination list (ADR-ARCH-055 decision 2), which catches a
/// contact restored from storage after the list was narrowed, and Twilio's settings must be set; for
/// an e-mail, Resend's. A setting left unset, possible outside Production only, or a destination list
/// missing or invalid, fails the send as <see cref="DeliveryErrors.NotConfigured"/>; a country off the
/// list as <see cref="DeliveryErrors.OffDestinationList"/>.
/// </para>
/// <para>
/// Each send writes one entry (contract.md section 6): its kind, its channel and its contact masked by
/// <see cref="MaskedContact"/>, never <see cref="Contact.ToString"/>; for a failure, its error code and
/// what of the answer may be logged (its HTTP status, Twilio's integer code, the type of the exception
/// that ended it). Never the rendered text, which holds a code or a stop link, nor a credential, nor
/// the provider's identifier or error text, which are the provider's.
/// </para>
/// </remarks>
internal sealed partial class MessageDelivery(
    TwilioSms sms,
    ResendEmail email,
    MessageRendering rendering,
    DeliveryDestinations destinations,
    ILogger<MessageDelivery> logger) : IMessageDelivery
{
    private const string SmsChannel = "SMS";
    private const string EmailChannel = "e-mail";

    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    public async Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(message);

        var isSms = to.Kind == ContactKind.Phone;
        var channel = isSms ? SmsChannel : EmailChannel;
        var masked = MaskedContact.Of(to).Value;

        if (rendering.Renderer is not { } renderer)
            return NotSent(message, channel, masked, DeliveryErrors.NotConfigured, MessagesOptions.Section);

        ChannelAnswer answer;
        if (isSms)
        {
            if (destinations.List is not { } list)
                return NotSent(message, channel, masked, DeliveryErrors.NotConfigured, "Contacts:Destinations");

            if (!list.Contains(Phones.Parse(to.Value, null).CountryCode))
                return NotSent(message, channel, masked, DeliveryErrors.OffDestinationList, "Contacts:Destinations");

            if (!sms.IsConfigured)
                return NotSent(message, channel, masked, DeliveryErrors.NotConfigured, TwilioOptions.Section);

            answer = await sms.SendAsync(to.Value, renderer.Sms(message).Text, cancellationToken);
        }
        else
        {
            if (!email.IsConfigured)
                return NotSent(message, channel, masked, DeliveryErrors.NotConfigured, ResendOptions.Section);

            var rendered = renderer.Email(message);
            answer = await email.SendAsync(to.Value, rendered.Subject, rendered.Body, cancellationToken);
        }

        if (answer.Result.IsSuccess)
        {
            LogSent(message.Kind, channel, masked, answer.Status);
        }
        else
        {
            LogFailed(message.Kind, channel, masked, answer.Result.Error.Code.ToString(), answer.Status, answer.ProviderCode, answer.ExceptionType);
        }

        return answer.Result;
    }

    private Result<SentMessage> NotSent(Message message, string channel, string masked, Error error, string setting)
    {
        LogNotSent(message.Kind, channel, masked, error.Code.ToString(), setting);
        return error;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The {Kind} message by {Channel} to {Contact} was accepted by the provider (HTTP {Status}).")]
    private partial void LogSent(MessageKind kind, string channel, string contact, int? status);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The {Kind} message by {Channel} to {Contact} was not sent: {Error} (HTTP {Status}, provider code {ProviderCode}, exception {ExceptionType}).")]
    private partial void LogFailed(MessageKind kind, string channel, string contact, string error, int? status, int? providerCode, string? exceptionType);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The {Kind} message by {Channel} to {Contact} was not sent, before any request: {Error} ({Setting}).")]
    private partial void LogNotSent(MessageKind kind, string channel, string contact, string error, string setting);
}
