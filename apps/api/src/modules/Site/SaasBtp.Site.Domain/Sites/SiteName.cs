using MicroKit.Result;

namespace SaasBtp.Site.Domain.Sites;

/// <summary>
/// The name of a site, as the person who created it typed it. It is measured as a company's name is
/// (BP006-R4; BP-001 contract.md §2); the rule is written again here, since no module references another
/// (ADR-ARCH-034 decision 4). It is built only through <see cref="Create"/>, so that every instance holds
/// a measured name.
/// </summary>
public sealed record SiteName
{
    /// <summary>The most Unicode scalar values the name may hold.</summary>
    public const int MaxLength = 200;

    private SiteName(string value) => Value = value;

    /// <summary>The name, without the white space around it, otherwise as typed and not normalized.</summary>
    public string Value { get; }

    /// <summary>
    /// Measures <paramref name="typed"/>: the white space <see cref="string.Trim()"/> removes is removed
    /// from both ends; what remains is counted in Unicode scalar values, never in UTF-16 code units or
    /// text elements.
    /// </summary>
    /// <param name="typed">The name as typed; null counts as missing.</param>
    /// <returns>The name, or <see cref="SiteNameErrors.Missing"/> or <see cref="SiteNameErrors.TooLong"/>.</returns>
    public static Result<SiteName> Create(string? typed)
    {
        var trimmed = (typed ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return SiteNameErrors.Missing;

        var scalarValues = 0;
        foreach (var _ in trimmed.EnumerateRunes())
        {
            if (++scalarValues > MaxLength)
                return SiteNameErrors.TooLong;
        }

        return new SiteName(trimmed);
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}
