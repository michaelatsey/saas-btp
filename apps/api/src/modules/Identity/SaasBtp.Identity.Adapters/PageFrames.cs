using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters;

/// <summary>What the renderers of the pages share (ADR-ARCH-091): the frame, and a text with the status it is drawn with.</summary>
internal static class PageFrames
{
    /// <summary>The frame of every page.</summary>
    public static readonly PageFrame Frame = new(PageStylesheet.Path, PageIcon.Path, PageTexts.ProductName, PageTexts.Statement);

    /// <summary><paramref name="text"/> with its status, or null without a text.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    public static PageMessage? Message(string? text)
    {
        if (text is null)
            return null;
        var status = PageTexts.StatusOf(text);
        return new PageMessage(text, status, PageTexts.WordOf(status));
    }
}
