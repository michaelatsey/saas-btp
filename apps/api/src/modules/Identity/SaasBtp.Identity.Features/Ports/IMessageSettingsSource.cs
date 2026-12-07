using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The configured placeholders of every message (contract.md section 7), the operator's phone number
/// and e-mail address among them (ADR-ARCH-050 decision 1: configuration of the identity service, the
/// same everywhere), as the module's Adapters read them from the <c>Messages</c> group. A port of the
/// Features project, since the handlers cannot reach the Adapters that implement it (ADR-ARCH-034
/// decision 1).
/// </summary>
internal interface IMessageSettingsSource
{
    /// <summary>
    /// The settings, or <see langword="null"/> when the <c>Messages</c> group is unset, which only
    /// Production refuses at start. A malformed group never reaches it: the host refuses to start.
    /// </summary>
    MessageSettings? Settings { get; }
}
