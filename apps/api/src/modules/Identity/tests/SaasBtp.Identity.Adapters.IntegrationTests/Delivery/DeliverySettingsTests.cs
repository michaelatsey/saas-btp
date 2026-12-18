using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// The delivery's settings, checked when the host starts (<c>ValidateOnStart</c>, run here through
/// <see cref="IStartupValidator"/>): in Production every group complete and valid, and no base
/// address; elsewhere a group either entirely unset or complete and valid, and a base address only in
/// Development, on a loopback host (#264, Done when 5; the maintainer's decisions of 2026-11-29). A
/// refusal names its setting, never a value. The host does not register the module while it
/// generates its OpenAPI document (ADR-ARCH-057 decision 9, Program.cs, #343).
/// </summary>
public sealed class DeliverySettingsTests
{
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Development")]
    public void EveryGroupCompleteAndValidIsAccepted(string environment)
    {
        var settings = DeliveryBench.Settings(null);

        Assert.Null(StartFailure(environment, settings));
    }

    [Theory]
    [InlineData("Messages")]
    [InlineData("Delivery:Twilio")]
    [InlineData("Delivery:Resend")]
    public void InProductionAnUnsetGroupRefusesTheStart(string group)
    {
        var settings = DeliveryBench.Settings(null);
        foreach (var key in DeliveryBench.Groups[group])
            settings.Remove(key);

        var failure = StartFailure("Production", settings);

        Assert.NotNull(failure);
        Assert.Contains(group, failure, StringComparison.Ordinal);
    }

    /// <summary>
    /// The environment's name is compared as the host compares it, ignoring case
    /// (<c>HostEnvironmentEnvExtensions.IsProduction</c>): <c>production</c> is Production (code review of #264).
    /// </summary>
    [Theory]
    [InlineData("production")]
    [InlineData("PRODUCTION")]
    public void AnEnvironmentNamedInAnotherCaseIsTheSame(string environment)
    {
        var settings = DeliveryBench.Settings(null);
        foreach (var key in DeliveryBench.Groups["Delivery:Twilio"])
            settings.Remove(key);
        Assert.NotNull(StartFailure(environment, settings));

        var withBaseAddress = DeliveryBench.Settings(null);
        withBaseAddress["Delivery:Resend:BaseAddress"] = "http://127.0.0.1:5099";
        Assert.Null(StartFailure("development", withBaseAddress));
    }

    [Theory]
    [InlineData("Staging", "Messages")]
    [InlineData("Staging", "Delivery:Twilio")]
    [InlineData("Staging", "Delivery:Resend")]
    [InlineData("Development", "Messages")]
    [InlineData("Development", "Delivery:Twilio")]
    [InlineData("Development", "Delivery:Resend")]
    public void OutsideProductionAnUnsetGroupIsAccepted(string environment, string group)
    {
        var settings = DeliveryBench.Settings(null);
        foreach (var key in DeliveryBench.Groups[group])
            settings.Remove(key);

        Assert.Null(StartFailure(environment, settings));
    }

    public static readonly TheoryData<string, string, string?> InvalidValues = new()
    {
        { "Delivery:Twilio", "Delivery:Twilio:AccountSid", null },
        { "Delivery:Twilio", "Delivery:Twilio:AccountSid", "SKaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" },
        { "Delivery:Twilio", "Delivery:Twilio:AccountSid", "ACaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" },
        { "Delivery:Twilio", "Delivery:Twilio:ApiKeySid", "ACbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" },
        { "Delivery:Twilio", "Delivery:Twilio:ApiKeySid", "SKbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbg" },
        { "Delivery:Twilio", "Delivery:Twilio:ApiKeySecret", null },
        { "Delivery:Twilio", "Delivery:Twilio:ApiKeySecret", " secret-with-space " },
        { "Delivery:Twilio", "Delivery:Twilio:SenderId", null },
        { "Delivery:Twilio", "Delivery:Twilio:SenderId", "+2250747318432" },
        { "Delivery:Twilio", "Delivery:Twilio:SenderId", "SaaSBTPCodes" },
        { "Delivery:Twilio", "Delivery:Twilio:SenderId", "12345" },
        { "Delivery:Twilio", "Delivery:Twilio:SenderId", "SaaS-BTP" },
        { "Delivery:Twilio", "Delivery:Twilio:SenderId", "Sàas" },
        { "Delivery:Resend", "Delivery:Resend:ApiKey", null },
        { "Delivery:Resend", "Delivery:Resend:ApiKey", "re_key\nsecond-line" },
        { "Delivery:Resend", "Delivery:Resend:From", null },
        { "Delivery:Resend", "Delivery:Resend:From", "not an address" },
        { "Messages", "Messages:OperatorPhone", "0747318432" },
        { "Messages", "Messages:PlatformName", null },
    };

    /// <summary>A group partly set, or with a value of the wrong form, refuses the start in every environment.</summary>
    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void AnInvalidOrMissingValueRefusesTheStartInEveryEnvironment(string group, string key, string? value)
    {
        foreach (var environment in new[] { "Production", "Staging", "Development" })
        {
            var settings = DeliveryBench.Settings(null);
            settings[key] = value;

            var failure = StartFailure(environment, settings);

            Assert.NotNull(failure);
            Assert.Contains(group, failure, StringComparison.Ordinal);
            if (!string.IsNullOrWhiteSpace(value))
                Assert.DoesNotContain(value.Trim(), failure, StringComparison.Ordinal);
            Assert.DoesNotContain(DeliveryBench.ApiKeySecret, failure, StringComparison.Ordinal);
            Assert.DoesNotContain(DeliveryBench.ResendKey, failure, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Delivery:Twilio:SenderId", "A")]
    [InlineData("Delivery:Twilio:SenderId", "SaaS BTP 26")]
    [InlineData("Delivery:Twilio:SenderId", "ABCDEFGHIJK")]
    [InlineData("Delivery:Twilio:SenderId", " SaaS BTP ")]
    [InlineData("Delivery:Resend:From", "codes@notify.saasbtp.ci")]
    public void ValuesOfTheDocumentedFormsAreAccepted(string key, string value)
    {
        var settings = DeliveryBench.Settings(null);
        settings[key] = value;

        Assert.Null(StartFailure("Production", settings));
    }

    /// <summary>
    /// The callbacks' secrets (#265, ADR-ARCH-075) are optional in every environment, Production included, and
    /// outside their group's completeness: an unset secret only makes its endpoint refuse every callback, so that no
    /// host that starts today stops (the maintainer's constraint in #265). Staging sets the Resend group and no
    /// webhook secret.
    /// </summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Development")]
    public void EachCallbackSecretUnsetIsAccepted(string environment)
    {
        Assert.Null(StartFailure(environment, DeliveryBench.Settings(null)));

        var twilioUnset = DeliveryBench.Settings(null);
        foreach (var key in DeliveryBench.Groups["Delivery:Twilio"])
            twilioUnset.Remove(key);
        if (environment != "Production")
            Assert.Null(StartFailure(environment, twilioUnset));
    }

    /// <summary>
    /// A callback secret set with no other setting of its group is no partly set group: the endpoint verifies
    /// callbacks whether or not the host sends through that provider.
    /// </summary>
    [Theory]
    [InlineData("Staging")]
    [InlineData("Development")]
    public void ACallbackSecretAloneIsNoPartlySetGroup(string environment)
    {
        var settings = DeliveryBench.Settings(null);
        foreach (var key in DeliveryBench.Groups["Delivery:Twilio"].Concat(DeliveryBench.Groups["Delivery:Resend"]))
            settings.Remove(key);
        settings["Delivery:Twilio:AuthToken"] = DeliveryBench.AuthToken;
        settings["Delivery:Resend:WebhookSecret"] = DeliveryBench.WebhookSecret;

        Assert.Null(StartFailure(environment, settings));
    }

    /// <summary>
    /// Values of the documented forms are accepted in every environment. Twilio's pages read state no form for the
    /// Auth Token, so any configured text is one; Svix's manual verification page states the webhook secret's:
    /// "the base64 portion of your signing secret (this is the part after the <c>whsec_</c> prefix)".
    /// </summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Development")]
    public void CallbackSecretsOfTheDocumentedFormsAreAccepted(string environment)
    {
        foreach (var (key, value) in new[]
        {
            ("Delivery:Twilio:AuthToken", DeliveryBench.AuthToken),
            ("Delivery:Twilio:AuthToken", "0123456789abcdef0123456789abcdef"),
            ("Delivery:Resend:WebhookSecret", DeliveryBench.WebhookSecret),
            ("Delivery:Resend:WebhookSecret", "whsec_" + Convert.ToBase64String([0x01])),
        })
        {
            var settings = DeliveryBench.Settings(null);
            settings[key] = value;

            Assert.Null(StartFailure(environment, settings));
        }
    }

    public static readonly TheoryData<string, string> MalformedCallbackSecrets = new()
    {
        { "Delivery:Twilio:AuthToken", " token-with-space " },
        { "Delivery:Twilio:AuthToken", "token\nsecond-line" },
        { "Delivery:Resend:WebhookSecret", "c2VjcmV0LWtleQ==" },
        { "Delivery:Resend:WebhookSecret", "whsec_" },
        { "Delivery:Resend:WebhookSecret", "whsec_not base64!" },
        { "Delivery:Resend:WebhookSecret", "WHSEC_c2VjcmV0LWtleQ==" },
    };

    /// <summary>A callback secret set against its rule refuses the start in every environment, naming it and not its value.</summary>
    [Theory]
    [MemberData(nameof(MalformedCallbackSecrets))]
    public void AMalformedCallbackSecretRefusesTheStartInEveryEnvironment(string key, string value)
    {
        foreach (var environment in new[] { "Production", "Staging", "Development" })
        {
            var settings = DeliveryBench.Settings(null);
            settings[key] = value.Replace("\\n", "\n", StringComparison.Ordinal);

            var failure = StartFailure(environment, settings);

            Assert.NotNull(failure);
            Assert.Contains(key, failure, StringComparison.Ordinal);
            // The rules name the form (whsec_ then base64): the value is looked for in what is not a rule's own text.
            var beyondTheRules = failure
                .Replace(SaasBtp.Identity.Adapters.Delivery.DeliverySettings.AuthTokenRule, "", StringComparison.Ordinal)
                .Replace(SaasBtp.Identity.Adapters.Delivery.DeliverySettings.WebhookSecretRule, "", StringComparison.Ordinal);
            Assert.DoesNotContain(value.Trim(), beyondTheRules, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Production", "Delivery:Twilio:BaseAddress")]
    [InlineData("Production", "Delivery:Resend:BaseAddress")]
    [InlineData("Staging", "Delivery:Twilio:BaseAddress")]
    [InlineData("Staging", "Delivery:Resend:BaseAddress")]
    public void OutsideDevelopmentABaseAddressRefusesTheStart(string environment, string key)
    {
        var settings = DeliveryBench.Settings(null);
        settings[key] = "http://127.0.0.1:5099/";

        var failure = StartFailure(environment, settings);

        Assert.NotNull(failure);
        Assert.Contains(key, failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://api.twilio.com")]
    [InlineData("http://10.0.0.1:8080")]
    [InlineData("http://stub.example.test")]
    [InlineData("/relative")]
    [InlineData("http://127.0.0.1:5099/path")]
    [InlineData("http://127.0.0.1:5099/?q=1")]
    [InlineData("ftp://127.0.0.1")]
    public void InDevelopmentABaseAddressMustBeALoopbackOrigin(string address)
    {
        var settings = DeliveryBench.Settings(null);
        settings["Delivery:Twilio:BaseAddress"] = address;

        var failure = StartFailure("Development", settings);

        Assert.NotNull(failure);
        Assert.Contains("Delivery:Twilio:BaseAddress", failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5099")]
    [InlineData("http://127.0.0.1:5099/")]
    [InlineData("https://localhost:5099")]
    [InlineData("http://[::1]:5099")]
    public void InDevelopmentALoopbackBaseAddressIsAccepted(string address)
    {
        var settings = DeliveryBench.Settings(null);
        settings["Delivery:Resend:BaseAddress"] = address;

        Assert.Null(StartFailure("Development", settings));
    }

    [Fact]
    public void ThePublicEntryPointReadsProductionFromABareConfiguration()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration([]));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // Each group fails on its own, so the start reports them together.
        var exception = Assert.Throws<AggregateException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.All(exception.InnerExceptions, inner => Assert.IsType<OptionsValidationException>(inner));
        Assert.Contains("Delivery:Twilio", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void ThePublicEntryPointReadsTheEnvironmentKey(string environment)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration(new Dictionary<string, string?> { ["environment"] = environment }));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    /// <summary>What the host's start would report: the validation failures, or null.</summary>
    private static string? StartFailure(string environment, Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration(settings), environment);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        try
        {
            provider.GetRequiredService<IStartupValidator>().Validate();
            return null;
        }
        catch (OptionsValidationException exception)
        {
            return exception.Message;
        }
        catch (AggregateException exception)
        {
            return string.Join(" | ", exception.InnerExceptions.Select(inner => inner.Message));
        }
    }
}
