using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OpenIddict.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// The identity host's application store (ADR-ARCH-061 decision 3): OpenIddict 7.9.0's EF Core application
/// store, with <see cref="DeleteAsync"/> refused (decision 1): it deletes an application's tokens and
/// authorizations in bulk (lines 151 to 159), outside the lock order, and the identity host never deletes an
/// application. Registered by <c>IdentityModule</c> with <c>ReplaceApplicationStore</c>. Every other method
/// is OpenIddict's.
/// </summary>
internal sealed class IdentityApplicationStore(
    IMemoryCache cache,
    IOpenIddictEntityFrameworkCoreContext context,
    IOptionsMonitor<OpenIddictEntityFrameworkCoreOptions> options)
    : OpenIddictEntityFrameworkCoreApplicationStore<
        OpenIddictEntityFrameworkCoreApplication<Guid>,
        OpenIddictEntityFrameworkCoreAuthorization<Guid>,
        OpenIddictEntityFrameworkCoreToken<Guid>,
        Guid>(cache, context, options)
{
    /// <summary>Refused (ADR-ARCH-061 decision 1).</summary>
    public override ValueTask DeleteAsync(OpenIddictEntityFrameworkCoreApplication<Guid> application, CancellationToken cancellationToken) =>
        throw ExcludedStatement.Refused(nameof(IdentityApplicationStore), nameof(DeleteAsync));
}
