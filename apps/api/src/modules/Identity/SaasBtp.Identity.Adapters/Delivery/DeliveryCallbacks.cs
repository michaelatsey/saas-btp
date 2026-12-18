using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The providers' callbacks, each read by its channel's provider (#265, ADR-ARCH-075): Twilio's for SMS
/// (<see cref="TwilioStatusCallback"/>), Resend's for e-mail (<see cref="ResendStatusCallback"/>), as the delivery
/// port sends them (ADR-ARCH-045 decisions 2 and 3).
/// </summary>
internal sealed class DeliveryCallbacks(TwilioStatusCallback twilio, ResendStatusCallback resend) : IDeliveryCallbacks
{
    /// <inheritdoc />
    public CallbackVerdict Read(DeliveryCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        return callback.Channel switch
        {
            ContactKind.Phone => twilio.Read(callback),
            ContactKind.Email => resend.Read(callback),
            _ => new CallbackVerdict.Refused(),
        };
    }
}
