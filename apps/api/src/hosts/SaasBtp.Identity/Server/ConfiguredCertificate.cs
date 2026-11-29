namespace SaasBtp.Identity.Server;

/// <summary>A certificate of the settings, with the setting it was read from, named in every refusal and log.</summary>
/// <param name="Setting">The setting, <c>Identity:SigningCertificates:0</c> for instance.</param>
/// <param name="Certificate">The certificate, with its private key.</param>
internal sealed record ConfiguredCertificate(string Setting, X509Certificate2 Certificate);
