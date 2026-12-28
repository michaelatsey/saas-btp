using System.Text;

namespace SaasBtp.Identity.Features.PageAssets;

/// <summary>
/// The icon of the identity host's pages (ADR-ARCH-091), served at <see cref="Path"/>: the letter R in the theme's <c>primary</c> on
/// its <c>background</c>, in light, provisional until the logo is decided. An SVG image, its colours the hexadecimal values that
/// <c>design/registry.json</c> records, which every browser that draws an SVG icon reads.
/// </summary>
internal static class PageIcon
{
    /// <summary>The icon's path, the one a browser asks for by itself.</summary>
    public const string Path = "/favicon.ico";

    /// <summary>The icon, UTF-8.</summary>
    public static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Text);

    /// <summary>The icon.</summary>
    internal const string Text = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32">
  <rect width="32" height="32" rx="6" fill="#f6f5f2"/>
  <path fill="#1b2430" fill-rule="evenodd" d="M9 7h8.5a6.5 6.5 0 0 1 2.6 12.46L25 25h-5.2l-4.3-5h-2v5H9zM13.5 11v5h4a2.5 2.5 0 0 0 0-5z"/>
</svg>

""";
}
