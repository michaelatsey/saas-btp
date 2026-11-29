namespace SaasBtp.Identity.Server;

/// <summary>
/// Applies the host's order to the signing credentials after OpenIddict's own post-configuration
/// (ADR-ARCH-060), so that the order never depends on how OpenIddict sorts raw keys.
/// </summary>
/// <remarks>
/// <para>
/// <c>OpenIddictServerConfiguration</c> is an <c>IPostConfigureOptions&lt;OpenIddictServerOptions&gt;</c>
/// that <c>AddServer</c> registers (OpenIddict 7.9.0, <c>OpenIddictServerExtensions.cs</c>); it sorts the
/// credentials with <c>List&lt;T&gt;.Sort</c>, under which two raw keys compare as equal. Post-configuration
/// runs in registration order, and this one is registered after <c>AddServer</c>, so it runs last.
/// </para>
/// <para>
/// Re-ordering the list then is enough, because OpenIddict reads it where it is used: signing takes
/// <c>SigningCredentials.First()</c> (<c>OpenIddictServerHandlers.Protection.cs</c>), the JWKS enumerates
/// it (<c>OpenIddictServerHandlers.Discovery.cs</c>), and <c>TokenValidationParameters.IssuerSigningKeys</c>
/// is a deferred query over it (<c>OpenIddictServerConfiguration.cs</c>, after the sort). The order is
/// applied with <c>Enumerable.OrderBy</c>, a stable sort, by each key's position in
/// <see cref="SigningKeyOrder"/>.
/// </para>
/// </remarks>
internal sealed class SigningKeyOrderRestorer(SigningKeyOrder order) : IPostConfigureOptions<OpenIddictServerOptions>
{
    public void PostConfigure(string? name, OpenIddictServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (order.KeyIds.Count == 0)
        {
            return;
        }

        var ordered = options.SigningCredentials
            .OrderBy(credentials => Position(credentials.Key.KeyId))
            .ToList();
        options.SigningCredentials.Clear();
        options.SigningCredentials.AddRange(ordered);
    }

    private int Position(string? keyId)
    {
        for (var index = 0; index < order.KeyIds.Count; index++)
        {
            if (string.Equals(order.KeyIds[index], keyId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return int.MaxValue;
    }
}
