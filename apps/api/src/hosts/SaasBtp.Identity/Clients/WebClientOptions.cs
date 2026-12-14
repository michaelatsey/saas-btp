namespace SaasBtp.Identity.Clients;

/// <summary>The web client's settings, section <c>Identity:WebClient</c>; neither is a secret.</summary>
internal sealed class WebClientOptions
{
    /// <summary>The web client's one redirect URI.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>The BFF's public key, one <c>PUBLIC KEY</c> PEM block; its private key is the BFF's alone.</summary>
    public string? PublicKey { get; set; }
}
