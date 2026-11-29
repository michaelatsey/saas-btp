namespace SaasBtp.Identity.Server;

/// <summary>
/// The scopes the identity service grants besides <c>offline_access</c>, each registered with
/// <c>RegisterScopes</c> (ADR-ARCH-057 decision 2, ADR-ARCH-059 decisions 4 and 9).
/// </summary>
internal static class IdentityScopes
{
    public const string Api = "api";

    public const string Identity = "identity";

    public const string Sync = "sync";
}
