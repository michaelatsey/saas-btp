namespace SaasBtp.Identity.Pages;

/// <summary>What surrounds every page's own content (ADR-ARCH-091), as <see cref="PageView"/> renders it.</summary>
/// <param name="Stylesheet">The path of the pages' stylesheet.</param>
/// <param name="Icon">The path of the pages' icon.</param>
/// <param name="ProductName">The product's name.</param>
/// <param name="StatementTitle">The statement's title: what the product is, shown on a computer only.</param>
/// <param name="Statement">The statement's sentence.</param>
/// <param name="Points">What the product does, each a title and its sentence.</param>
public sealed record PageFrame(
    string Stylesheet, string Icon, string ProductName, string StatementTitle, string Statement,
    IReadOnlyList<KeyValuePair<string, string>> Points);
