using System.Drawing;
using System.Text.Json;
using System.Text.RegularExpressions;
using SaasBtp.Identity.Features.PageAssets;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The stylesheet and the icon of the identity host's pages against the product's theme, <c>design/registry.json</c>
/// (ADR-ARCH-091): a value, or a token, changed on one side alone fails here.
/// </summary>
public sealed partial class PageStylesheetTests
{
    private static readonly string Light = Blocks()[0];

    private static readonly string Dark = Blocks()[1];

    [Fact]
    public void ADR_ARCH_091_TheLightVariablesAreTheThemesAndNoOther() =>
        AssertSame([.. Theme("theme"), .. Theme("light")], Variables(Light));

    [Fact]
    public void ADR_ARCH_091_TheDarkVariablesAreTheThemesAndNoOther()
    {
        AssertSame(Theme("dark"), Variables(Dark));
        Assert.Contains("@media (prefers-color-scheme: dark) {\n  " + Dark, PageStylesheet.Text, StringComparison.Ordinal);
    }

    /// <summary>A browser applies a block's last declaration without its semicolon: the comparison reads it too.</summary>
    [Theory]
    [InlineData("--added: 1px")]
    [InlineData("--background: #202020")]
    [InlineData("--background:#202020")]
    public void ADR_ARCH_091_AVariableAddedOrRepeatedLastWithoutASemicolonIsRefused(string declaration)
    {
        foreach (var (block, theme) in new[] { (Light, Theme("theme").Concat(Theme("light")).ToList()), (Dark, Theme("dark")) })
        {
            AssertSame(theme, Variables(block));
            var changed = block[..^1] + declaration + " }";
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSame(theme, Variables(changed)));
        }
    }

    [Fact]
    public void ADR_ARCH_091_EveryOtherRuleTakesItsColoursFromTheVariables()
    {
        var rest = Comment().Replace(PageStylesheet.Text.Replace(Light, "", StringComparison.Ordinal).Replace(Dark, "", StringComparison.Ordinal), "");
        var declared = Variables(Light).Select(variable => variable.Key).ToHashSet(StringComparer.Ordinal);

        Assert.Equal([], LiteralColours(rest));
        Assert.DoesNotMatch(@"@import|--[a-z0-9-]+\s*:", rest);
        // The two fonts are all it loads, from this host.
        Assert.Equal([$"\"{PageFonts.TextPath}\"", $"\"{PageFonts.HeadingPath}\""], Url().Matches(rest).Select(match => match.Groups[1].Value));
        var used = Used().Matches(rest).Select(match => match.Groups[1].Value).ToList();
        Assert.NotEmpty(used);
        Assert.All(used, name => Assert.Contains(name, declared));
    }

    /// <summary>The check itself finds each form of a colour, and leaves the variables and the keywords alone.</summary>
    [Fact]
    public void ALiteralColourIsFoundWhateverItsForm()
    {
        foreach (var value in new[] { "#fff", "#1e140e", "rgb(0 0 0)", "oklch(0.5 0 0)", "color-mix(in oklch, var(--a), var(--b))", "1px solid red", "Black" })
            Assert.Single(LiteralColours($"a {{\n  color: {value};\n}}"));
        // The last declaration of a rule may have no semicolon.
        Assert.Single(LiteralColours("a { color: #202020 }"));
        foreach (var value in new[] { "var(--foreground)", "1px solid var(--border)", "transparent", "light dark", "currentcolor" })
            Assert.Empty(LiteralColours($"a {{\n  color: {value};\n}}"));
    }

    [Fact]
    public void ADR_ARCH_091_TheIconIsDrawnInTheThemesPrimaryOnItsBackground()
    {
        var hex = Item().GetProperty("meta").GetProperty("hex").GetProperty("light");

        Assert.Equal(
            [hex.GetProperty("background").GetString()!, hex.GetProperty("primary").GetString()!],
            Fill().Matches(PageIcon.Text).Select(match => match.Groups[1].Value));
        Assert.DoesNotMatch("style|<script|href", PageIcon.Text);
    }

    private static void AssertSame(IEnumerable<KeyValuePair<string, string>> theme, IEnumerable<KeyValuePair<string, string>> stylesheet) =>
        Assert.Equal(theme.OrderBy(variable => variable.Key, StringComparer.Ordinal), stylesheet.OrderBy(variable => variable.Key, StringComparer.Ordinal));

    private static JsonElement Item()
    {
        using var registry = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "registry.json")));
        return Assert.Single(registry.RootElement.GetProperty("items").EnumerateArray()).Clone();
    }

    private static List<KeyValuePair<string, string>> Theme(string block) =>
        [.. Item().GetProperty("cssVars").GetProperty(block).EnumerateObject().Select(value => KeyValuePair.Create(value.Name, value.Value.GetString()!))];

    /// <summary>Every declaration of <paramref name="block"/>, the last one with or without a semicolon; each must be a variable.</summary>
    private static List<KeyValuePair<string, string>> Variables(string block) =>
        [.. block[(block.IndexOf('{', StringComparison.Ordinal) + 1)..^1]
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(declaration =>
            {
                var variable = Variable().Match(declaration);
                Assert.True(variable.Success, $"Not a variable: {declaration}");
                return KeyValuePair.Create(variable.Groups[1].Value, variable.Groups[2].Value);
            })];

    /// <summary>The stylesheet's two variable blocks, light then dark.</summary>
    private static List<string> Blocks()
    {
        var blocks = Root().Matches(PageStylesheet.Text).Select(match => match.Value).ToList();
        Assert.Equal(2, blocks.Count);
        return blocks;
    }

    private static List<string> LiteralColours(string css)
    {
        // The named colours of CSS, and the older system ones; transparent and currentcolor name none.
        var named = Enum.GetNames<KnownColor>().Where(name => name != nameof(KnownColor.Transparent)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Declaration().Matches(css).Select(match => match.Groups[1].Value)
            .Where(value => Literal().IsMatch(value) || Word().Matches(Used().Replace(value, "")).Any(word => named.Contains(word.Value)))];
    }

    [GeneratedRegex(@":root \{[^}]*\}")]
    private static partial Regex Root();

    [GeneratedRegex(@"\A--([a-z0-9-]+):\s*([^;]+)\z")]
    private static partial Regex Variable();

    [GeneratedRegex(@"url\(([^)]*)\)?", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"var\(--([a-z0-9-]+)\)")]
    private static partial Regex Used();

    [GeneratedRegex(@"[a-z-]+:\s*([^;{}]+)[;}]")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"#[0-9a-f]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color|color-mix|light-dark)\(", RegexOptions.IgnoreCase)]
    private static partial Regex Literal();

    [GeneratedRegex("[A-Za-z]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("fill=\"([^\"]+)\"")]
    private static partial Regex Fill();
}
