namespace SaasBtp.Site.Adapters.Persistence;

/// <summary>What the module's tables share. Names are those of <c>0025__site__create_sites.sql</c>.</summary>
internal static class SiteTable
{
    /// <summary>The Site module's one schema (ADR-ARCH-033 §3, ADR-ARCH-034 §3).</summary>
    public const string Schema = "site";

    /// <summary>The longest state token, <c>in_progress</c>.</summary>
    public const int StateLength = 11;
}
