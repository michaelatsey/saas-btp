namespace SaasBtp.Identity.Features.PageAssets;

/// <summary>
/// The two fonts the theme names (ADR-ARCH-092), which the pages load from this host: the files of <c>Fonts/</c>, published beside
/// the host and read once at its start, the same as the web application's (<c>PageFontsTests</c>). Their origin and licence: <c>design/README.md</c>.
/// </summary>
internal static class PageFonts
{
    /// <summary>The font of the text.</summary>
    public const string TextPath = "/fonts/dm-sans.woff2";

    /// <summary>The font of the headings.</summary>
    public const string HeadingPath = "/fonts/instrument-sans.woff2";

    /// <summary>DM Sans, WOFF2.</summary>
    public static readonly byte[] Text = Read("dm-sans.woff2");

    /// <summary>Instrument Sans, WOFF2.</summary>
    public static readonly byte[] Heading = Read("instrument-sans.woff2");

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "PageAssets", "Fonts", name));
}
