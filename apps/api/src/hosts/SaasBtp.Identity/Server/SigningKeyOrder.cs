namespace SaasBtp.Identity.Server;

/// <summary>
/// The order <see cref="SigningKeys"/> gives the signing credentials, by key identifier, kept so that
/// <see cref="SigningKeyOrderRestorer"/> can apply it again once OpenIddict has sorted them (ADR-ARCH-060).
/// </summary>
internal sealed class SigningKeyOrder
{
    /// <summary>The key identifiers, the one that signs first.</summary>
    public IReadOnlyList<string> KeyIds { get; private set; } = [];

    /// <summary>Replaces the order, each time the server options are created.</summary>
    public void Set(IEnumerable<string> keyIds) => KeyIds = [.. keyIds];
}
