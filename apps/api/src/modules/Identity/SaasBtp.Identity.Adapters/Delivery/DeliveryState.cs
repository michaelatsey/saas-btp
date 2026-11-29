using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Contacts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The renderer of the messages (contract.md section 7), built once from <c>Messages</c> by
/// <see cref="MessageSettings.Create"/> (#264, Scope item 4), or none when the group is unset (outside
/// Production only). Reading it never throws: the host refuses to start with an invalid group, so the
/// options read here are valid or unset.
/// </summary>
internal sealed class MessageRendering(IOptions<MessagesOptions> options)
{
    private readonly Lazy<MessageRenderer?> _renderer = new(() =>
    {
        var messages = options.Value;
        if (messages.IsUnset)
            return null;

        var settings = MessageSettings.Create(messages.PlatformName, messages.OperatorPhone, messages.OperatorEmail, messages.IdentityOrigin);
        return settings.IsSuccess ? new MessageRenderer(settings.Value) : null;
    });

    /// <summary>The renderer, or null when <c>Messages</c> is unset.</summary>
    public MessageRenderer? Renderer => _renderer.Value;
}

/// <summary>
/// The destination list an SMS is checked against before any request (ADR-ARCH-055 decision 2), built
/// by the delivery itself from the bound <c>Contacts:Destinations</c> values with
/// <see cref="DestinationList.Create"/>, never through the validated options or the
/// <see cref="DestinationList"/> singleton, which throw when the setting is missing or invalid: here
/// such a list is none, and an SMS fails as not configured.
/// </summary>
internal sealed class DeliveryDestinations(IConfiguration configuration)
{
    private readonly Lazy<DestinationList?> _list = new(() =>
    {
        var options = new ContactDestinationsOptions();
        configuration.GetSection(ContactDestinationsOptions.Section).Bind(options);
        var list = DestinationList.Create(options.Destinations);
        return list.IsSuccess ? list.Value : null;
    });

    /// <summary>The list, or null when the setting is missing or invalid.</summary>
    public DestinationList? List => _list.Value;
}
