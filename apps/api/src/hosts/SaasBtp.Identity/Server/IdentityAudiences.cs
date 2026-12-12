namespace SaasBtp.Identity.Server;

/// <summary>
/// The audiences of the identity service's access tokens, each registered with
/// <c>RegisterAudiences</c> (ADR-ARCH-057 decision 1). The sync audience, when configured, is
/// <see cref="SyncAudience"/> (ADR-ARCH-059 decision 9).
/// </summary>
internal static class IdentityAudiences
{
    public const string Api = "saasbtp-api";

    public const string Identity = "saasbtp-identity";
}
