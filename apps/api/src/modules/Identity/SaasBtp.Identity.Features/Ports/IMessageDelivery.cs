using MicroKit.Result;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The one delivery port of the Identity module (ADR-ARCH-045 decision 1): every code, notice and
/// stop code is sent through it, by SMS to a phone number and by e-mail to an address. Its
/// implementation, in the module's Adapters, is the only code that knows a provider.
/// </summary>
/// <remarks>
/// <para>
/// A send renders <see cref="Message"/> for the contact's channel (contract.md section 7) and sends it.
/// It returns the provider's identifier of the message (<see cref="SentMessage"/>), which the caller
/// keeps with what it sent, or one of <see cref="DeliveryErrors"/>: a provider failure is a failed
/// send, never an exception.
/// </para>
/// <para>
/// The one exception it lets through is the caller's own cancellation: an
/// <see cref="OperationCanceledException"/> when <c>cancellationToken</c> is cancelled, which ends the
/// caller's unit of work and is no provider failure.
/// </para>
/// <para>
/// A failed send may still have reached the provider (<see cref="DeliveryErrors.Unavailable"/>: an
/// answer lost or unreadable). Retrying is the caller's (contract.md section 5).
/// </para>
/// </remarks>
internal interface IMessageDelivery
{
    /// <summary>Sends <paramref name="message"/> to <paramref name="to"/>.</summary>
    /// <param name="to">The contact the message is sent to, by its kind's channel.</param>
    /// <param name="message">The message, rendered for that channel.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The message the provider accepted, or the reason it was not sent.</returns>
    Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken cancellationToken);
}
