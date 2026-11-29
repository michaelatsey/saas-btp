using MicroKit.Result;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// What a channel's provider answered: the send's outcome, and what of the answer may be logged (the
/// HTTP status, Twilio's integer error code, or the type of the exception that ended the request).
/// </summary>
/// <param name="Result">The provider's identifier of the message, or why it was not sent.</param>
/// <param name="Status">The HTTP status of the answer, if one came.</param>
/// <param name="ProviderCode">Twilio's error <c>code</c>, if its answer held one.</param>
/// <param name="ExceptionType">The type name of the exception that ended the request, if one did.</param>
internal readonly record struct ChannelAnswer(Result<SentMessage> Result, int? Status, int? ProviderCode, string? ExceptionType);
