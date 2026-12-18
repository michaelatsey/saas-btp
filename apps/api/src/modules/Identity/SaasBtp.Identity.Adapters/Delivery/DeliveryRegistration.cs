using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>The delivery port, its two adapters, their settings and their readiness (ADR-ARCH-045).</summary>
internal static class DeliveryRegistration
{
    /// <summary>
    /// How long a provider has to answer: a send runs inside a unit of work that holds its locks
    /// (contract.md section 5), which <see cref="HttpClient"/>'s default of 100 s would hold.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The most bytes of an answer read: a send's answer is a small JSON object, and a larger one fails
    /// the send rather than being read whole.
    /// </summary>
    public const int MaxAnswerBytes = 64 * 1024;

    /// <summary>
    /// Registers the delivery for <paramref name="environment"/>. Nothing here throws when it is
    /// resolved, whatever the settings: they are checked when the host starts (<c>ValidateOnStart</c>),
    /// by <see cref="DeliverySettings"/>'s rules, and a group left unset, possible outside Production
    /// only, makes the sends that need it fail as not configured.
    /// </summary>
    public static IServiceCollection AddDelivery(this IServiceCollection services, IConfiguration configuration, string environment)
    {
        services.AddOptions<MessagesOptions>()
            .Bind(configuration.GetSection(MessagesOptions.Section))
            .Validate(options => DeliverySettings.IsValid(options, environment), DeliverySettings.MessagesRule)
            .ValidateOnStart();

        // The same settings, for the operator's contact information the sign-in pages show (#393).
        // Nothing else registers the port.
        services.AddSingleton<IMessageSettingsSource, ConfiguredMessageSettings>();

        services.AddOptions<TwilioOptions>()
            .Bind(configuration.GetSection(TwilioOptions.Section))
            .Validate(options => DeliverySettings.IsValid(options, environment), DeliverySettings.TwilioRule)
            .Validate(
                options => DeliverySettings.IsValidBaseAddress(options.BaseAddress, environment),
                DeliverySettings.BaseAddressRule($"{TwilioOptions.Section}:BaseAddress"))
            .Validate(options => DeliverySettings.IsValidAuthToken(options.AuthToken), DeliverySettings.AuthTokenRule)
            .ValidateOnStart();

        services.AddOptions<ResendOptions>()
            .Bind(configuration.GetSection(ResendOptions.Section))
            .Validate(options => DeliverySettings.IsValid(options, environment), DeliverySettings.ResendRule)
            .Validate(
                options => DeliverySettings.IsValidBaseAddress(options.BaseAddress, environment),
                DeliverySettings.BaseAddressRule($"{ResendOptions.Section}:BaseAddress"))
            .Validate(options => DeliverySettings.IsValidWebhookSecret(options.WebhookSecret), DeliverySettings.WebhookSecretRule)
            .ValidateOnStart();

        // A redirect is never followed (it comes back as an unavailable send), and the factory's own
        // log of each request (its URI, at Information) is removed: the delivery writes its own entries.
        services.AddHttpClient<TwilioSms>(TwilioSms.ClientName, Configure)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddHttpClient<ResendEmail>(ResendEmail.ClientName, Configure)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();

        services.AddSingleton<MessageRendering>();
        services.AddSingleton(new DeliveryDestinations(configuration));
        services.AddTransient<IMessageDelivery, MessageDelivery>();

        services.AddHealthChecks().Add(new HealthCheckRegistration(
            DeliveryHealthCheck.Name,
            provider => new DeliveryHealthCheck(
                environment,
                provider.GetRequiredService<IOptions<MessagesOptions>>(),
                provider.GetRequiredService<IOptions<TwilioOptions>>(),
                provider.GetRequiredService<IOptions<ResendOptions>>()),
            failureStatus: null,
            tags: [DeliveryHealthCheck.ReadinessTag]));

        return services;
    }

    /// <summary>
    /// A provider's client: <see cref="Timeout"/> over the whole answer, its body included, since each
    /// adapter reads the answer whole (<see cref="HttpCompletionOption.ResponseContentRead"/>), and at
    /// most <see cref="MaxAnswerBytes"/> of it.
    /// </summary>
    private static void Configure(HttpClient client)
    {
        client.Timeout = Timeout;
        client.MaxResponseContentBufferSize = MaxAnswerBytes;
    }
}
