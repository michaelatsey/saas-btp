namespace SaasBtp.Identity.Pages;

/// <summary>What surrounds every page's own content (ADR-ARCH-091), as <see cref="PageView"/> renders it.</summary>
/// <param name="Stylesheet">The path of the pages' stylesheet.</param>
/// <param name="Icon">The path of the pages' icon.</param>
/// <param name="ProductName">The product's name.</param>
/// <param name="Statement">What the product is for, shown on a computer only.</param>
public sealed record PageFrame(string Stylesheet, string Icon, string ProductName, string Statement);
