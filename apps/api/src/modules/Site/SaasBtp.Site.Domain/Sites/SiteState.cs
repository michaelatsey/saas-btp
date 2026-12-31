namespace SaasBtp.Site.Domain.Sites;

/// <summary>Where the works of a site stand (docs/domain/site.md, "State of a site"). #615 adds the other states.</summary>
public enum SiteState
{
    /// <summary>« En cours », the state in which every site is created (INV-SITE-02).</summary>
    InProgress = 0,
}

/// <summary>What a state says of its site.</summary>
public static class SiteStateExtensions
{
    /// <summary>Whether a site in this state counts as active (INV-SITE-02).</summary>
    /// <param name="state">The state.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value that is no state.</exception>
    public static bool CountsAsActive(this SiteState state) => state switch
    {
        SiteState.InProgress => true,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown state of a site."),
    };
}
