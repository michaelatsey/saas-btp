using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Operator.Read;

/// <summary>
/// Reads the operator's contact information (contract.md §3.1, ADR-ARCH-050 decision 1): the phone
/// number and e-mail address the notices give, from the same configured settings, so that the sign-in
/// pages and the notices cannot differ. It requires no caller.
/// </summary>
internal sealed class ReadOperatorHandler(IMessageSettingsSource source)
{
    /// <summary>The configured settings, or <see langword="null"/> when the <c>Messages</c> group is unset.</summary>
    public MessageSettings? Handle() => source.Settings;
}
