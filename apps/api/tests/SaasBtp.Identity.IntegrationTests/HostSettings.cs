namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The identity host's settings as environment variables, the way a deployment gives them from the
/// <c>saas-btp-identity</c> Doppler project (#271).
/// </summary>
internal static class HostSettings
{
    public const string ConnectionString = "ConnectionStrings__SaasBtp";

    public const string RedirectUri = "Identity__FieldClient__RedirectUri";

    /// <summary>The web client's one redirect URI (#320, ADR-ARCH-059 decision 6).</summary>
    public const string WebRedirectUriSetting = "Identity__WebClient__RedirectUri";

    /// <summary>The web client's public key, one <c>PUBLIC KEY</c> PEM block (#320).</summary>
    public const string WebPublicKey = "Identity__WebClient__PublicKey";

    /// <summary>The audience of the tokens PowerSync accepts (ADR-ARCH-059 decision 9).</summary>
    public const string SyncAudience = "Identity__SyncAudience";

    /// <summary>The address of the proxy in front of the host, required outside Development (#269).</summary>
    public const string KnownProxy = "ClientAddress__KnownProxy";

    /// <summary>A fake proxy address.</summary>
    public const string FakeProxy = "10.0.0.2";

    /// <summary>A redirect URI on a hostname other than the identity host's (ADR-ARCH-059 decision 5).</summary>
    public const string FieldRedirectUri = "https://field.example.test/sign-in/callback";

    /// <summary>An exact https redirect URI of the web application (ADR-ARCH-059 decision 6).</summary>
    public const string WebRedirectUri = "https://app.example.test/bff/callback";

    public static string SigningCertificate(int index) => $"Identity__SigningCertificates__{index}";

    public static string EncryptionCertificate(int index) => $"Identity__EncryptionCertificates__{index}";

    /// <summary>The log message the host writes once the field client is in the store.</summary>
    public const string FieldClientRegistered = "The field client saasbtp-field is registered.";

    /// <summary>The log message the host writes once the web client is in the store.</summary>
    public const string WebClientRegistered = "The web client saasbtp-web is registered.";

    /// <summary>The log message the host writes when neither web client setting is set.</summary>
    public const string WebClientNotConfigured =
        "The web client saasbtp-web is not configured: neither Identity:WebClient:RedirectUri nor Identity:WebClient:PublicKey is set, so it is not registered.";

    /// <summary>The web client's two settings, with the test key pair's public key.</summary>
    public static Dictionary<string, string> WebClient() => new()
    {
        [WebRedirectUriSetting] = WebRedirectUri,
        [WebPublicKey] = TestClientKeys.WebPublicKeyPem,
    };

    /// <summary>The fake Twilio API key secret of <see cref="Delivery"/>, never to appear in an output.</summary>
    public const string TwilioKeySecret = "fake-twilio-key-secret-3Rw8";

    /// <summary>The fake Resend API key of <see cref="Delivery"/>, never to appear in an output.</summary>
    public const string ResendKey = "re_fake-resend-key-5Tz1";

    /// <summary>The settings of the message texts (contract.md section 7), by group.</summary>
    public static readonly string[] MessagesGroup =
        ["Messages__PlatformName", "Messages__OperatorPhone", "Messages__OperatorEmail", "Messages__IdentityOrigin"];

    /// <summary>The settings of Twilio, but its base address.</summary>
    public static readonly string[] TwilioGroup =
        ["Delivery__Twilio__AccountSid", "Delivery__Twilio__ApiKeySid", "Delivery__Twilio__ApiKeySecret", "Delivery__Twilio__SenderId"];

    /// <summary>The settings of Resend, but its base address.</summary>
    public static readonly string[] ResendGroup = ["Delivery__Resend__ApiKey", "Delivery__Resend__From"];

    public const string TwilioBaseAddress = "Delivery__Twilio__BaseAddress";

    public const string ResendBaseAddress = "Delivery__Resend__BaseAddress";

    /// <summary>
    /// Fake values of the delivery's settings (#264): the message texts' placeholders, Twilio's and
    /// Resend's, each of the form the host requires, none a real credential.
    /// </summary>
    public static Dictionary<string, string> Delivery() => new()
    {
        ["Messages__PlatformName"] = "SaaS BTP",
        ["Messages__OperatorPhone"] = "+2252722204000",
        ["Messages__OperatorEmail"] = "operateur@saasbtp.ci",
        ["Messages__IdentityOrigin"] = "https://id.saasbtp.ci",
        ["Delivery__Twilio__AccountSid"] = "AC00000000000000000000000000000000",
        ["Delivery__Twilio__ApiKeySid"] = "SK00000000000000000000000000000000",
        ["Delivery__Twilio__ApiKeySecret"] = TwilioKeySecret,
        ["Delivery__Twilio__SenderId"] = "SaaS BTP",
        ["Delivery__Resend__ApiKey"] = ResendKey,
        ["Delivery__Resend__From"] = "SaaS BTP <codes@notify.saasbtp.ci>",
    };

    /// <summary>
    /// The field client's redirect URI, the web client's settings, one valid signing certificate, one
    /// valid encryption certificate, the fake delivery settings and a fake proxy address: every setting
    /// the host requires in Production but the connection string.
    /// </summary>
    public static Dictionary<string, string> Valid()
    {
        var settings = new Dictionary<string, string>
        {
            [RedirectUri] = FieldRedirectUri,
            [KnownProxy] = FakeProxy,
            [SigningCertificate(0)] = TestCertificates.Signing().Bundle,
            [EncryptionCertificate(0)] = TestCertificates.Encryption().Bundle,
        };
        foreach (var (name, value) in Delivery())
            settings[name] = value;
        foreach (var (name, value) in WebClient())
            settings[name] = value;

        return settings;
    }
}
