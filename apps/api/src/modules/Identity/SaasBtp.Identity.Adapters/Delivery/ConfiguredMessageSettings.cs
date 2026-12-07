using Microsoft.Extensions.Options;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The configured placeholders of every message, built once from <c>Messages</c> by
/// <see cref="MessageSettings.Create"/>, or none when the group is unset (outside Production only), for
/// the operator's contact information the sign-in pages show (contract.md §3.1). Reading it never
/// throws: the host refuses to start with an invalid group, so the options read here are valid or unset.
/// </summary>
/// <remarks>
/// <see cref="MessageRendering"/> reads the same options by the same rule for the notices, so that the
/// pages and the notices give the same contact (ADR-ARCH-050 decision 1): a change to when the group
/// counts as unset is made in both.
/// </remarks>
internal sealed class ConfiguredMessageSettings(IOptions<MessagesOptions> options) : IMessageSettingsSource
{
    private readonly Lazy<MessageSettings?> _settings = new(() =>
    {
        var messages = options.Value;
        if (messages.IsUnset)
            return null;

        var settings = MessageSettings.Create(messages.PlatformName, messages.OperatorPhone, messages.OperatorEmail, messages.IdentityOrigin);
        return settings.IsSuccess ? settings.Value : null;
    });

    public MessageSettings? Settings => _settings.Value;
}
