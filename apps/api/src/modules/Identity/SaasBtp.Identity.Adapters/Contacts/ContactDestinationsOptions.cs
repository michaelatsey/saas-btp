namespace SaasBtp.Identity.Adapters.Contacts;

/// <summary>
/// The destination list, a setting of the identity host and not a secret (ADR-ARCH-055 decision 2):
/// environment variables <c>Contacts__Destinations__0</c>, <c>Contacts__Destinations__1</c> and so
/// on, one country calling code each, <c>+225</c> in production, <c>+225</c> and <c>+33</c> in
/// staging.
/// </summary>
/// <remarks>
/// There is no default: a missing or invalid list fails when the list is first resolved, naming the
/// setting, and not when the host starts, so that the host starts, and writes its OpenAPI document
/// at build time, with no setting (ADR-ARCH-018 decision 5), as the API host's access token
/// settings do.
/// </remarks>
internal sealed class ContactDestinationsOptions
{
    public const string Section = "Contacts";

    /// <summary>The country calling codes, each <c>+</c> then its digits.</summary>
    public IList<string> Destinations { get; } = [];
}
