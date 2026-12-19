using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// A message a provider accepted: the provider's identifier of it, Twilio's <c>sid</c> for an SMS and
/// Resend's <c>id</c> for an e-mail, which the caller keeps with what it sent (#264).
/// </summary>
/// <remarks>
/// The identifier is the provider's text: it is written to no log, but the Error that names an accepted stop code whose
/// record failed (ADR-ARCH-080), with which the operator finds it at the provider.
/// </remarks>
/// <param name="ProviderMessageId">The provider's identifier of the message.</param>
internal sealed record SentMessage(string ProviderMessageId) : IValueObject;
