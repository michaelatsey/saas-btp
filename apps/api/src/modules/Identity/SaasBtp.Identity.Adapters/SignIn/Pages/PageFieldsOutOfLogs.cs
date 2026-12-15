using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// Removes the sign-in pages' own fields from the authorization request OpenIddict's server extracted
/// (#318; contract.md section 6), right after its extraction and before the server logs the request it
/// received: the contact, the code, the Turnstile token, the flow, the ticket and the creation never reach a log, and the
/// request the server validates holds only OAuth parameters. The pages read their fields from the form.
/// </summary>
internal sealed class PageFieldsOutOfLogs : IOpenIddictServerHandler<ExtractAuthorizationRequestContext>
{
    /// <summary>The pages' fields.</summary>
    public static readonly IReadOnlyList<string> Fields =
        ["step", "flow", "contact", "cf-turnstile-response", "code", "ticket", "creation", "created"];

    /// <summary>The handler's descriptor: right after OpenIddict's extraction from the GET or the POST.</summary>
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ExtractAuthorizationRequestContext>()
            .UseSingletonHandler<PageFieldsOutOfLogs>()
            .SetOrder(OpenIddictServerAspNetCoreHandlers.ExtractGetOrPostRequest<ExtractAuthorizationRequestContext>.Descriptor.Order + 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    /// <inheritdoc />
    public ValueTask HandleAsync(ExtractAuthorizationRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Request is { } request)
        {
            foreach (var field in Fields)
                request.RemoveParameter(field);
        }

        return ValueTask.CompletedTask;
    }
}
