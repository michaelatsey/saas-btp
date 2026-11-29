namespace SaasBtp.Identity.Server;

/// <summary>Whether the server signs or encrypts with OpenIddict's ephemeral keys, read by <see cref="ServerKeysHealthCheck"/>.</summary>
/// <param name="Ephemeral">True when a signing or an encryption key is ephemeral.</param>
internal sealed record ServerKeys(bool Ephemeral);
