using System.Text.Json;
using System.Text.RegularExpressions;
using SaasBtp.Identity.Features.PageAssets;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The fonts of the identity host's pages (ADR-ARCH-092). Each host's image is built from its own files, so the fonts are there
/// twice: compared here byte for byte, as the stylesheet's variables are with the theme.
/// </summary>
public sealed partial class PageFontsTests
{
    [Fact]
    public void ADR_ARCH_092_TheFontsAreTheWebApplications()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "web-fonts");
        Assert.Equal(["dm-sans.woff2", "instrument-sans.woff2"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(PageFonts.Text.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "dm-sans.woff2"))));
        Assert.True(PageFonts.Heading.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "instrument-sans.woff2"))));
    }

    [Fact]
    public void ADR_ARCH_092_TheStylesheetDeclaresTheFontsTheThemeNamesFirstAndHoldsBackNoText()
    {
        using var registry = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "registry.json")));
        var theme = registry.RootElement.GetProperty("items")[0].GetProperty("cssVars").GetProperty("theme");
        string First(string role) => theme.GetProperty(role).GetString()!.Split(',')[0].Trim('"');

        var faces = Face().Matches(PageStylesheet.Text).Select(match => match.Value).ToList();
        Assert.Equal(2, faces.Count);
        foreach (var (face, family, path) in new[] { (faces[0], First("font-sans"), PageFonts.TextPath), (faces[1], First("font-heading"), PageFonts.HeadingPath) })
        {
            Assert.Contains($"font-family: \"{family}\";", face, StringComparison.Ordinal);
            Assert.Contains($"src: url(\"{path}\") format(\"woff2\");", face, StringComparison.Ordinal);
            Assert.Contains("font-display: swap;", face, StringComparison.Ordinal);
        }
    }

    [GeneratedRegex(@"@font-face \{[^}]*\}")]
    private static partial Regex Face();
}
