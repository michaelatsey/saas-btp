using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters;

/// <summary>What the renderers of the pages share (ADR-ARCH-091): the frame, and a text with the status it is drawn with.</summary>
internal static class PageFrames
{
    /// <summary>The frame of every page.</summary>
    public static readonly PageFrame Frame = new(PageStylesheet.Path, PageIcon.Path, PageTexts.ProductName,
        PageTexts.StatementTitle, PageTexts.Statement, PageTexts.Points);

    /// <summary><paramref name="text"/> with its status, or null without a text.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    public static PageMessage? Message(string? text)
    {
        if (text is null)
            return null;
        var status = PageTexts.StatusOf(text);
        return new PageMessage(text, status, PageTexts.WordOf(status));
    }

    /// <summary>An alert with its status: above the form, or under its field when it is about what was typed there.</summary>
    public static (PageMessage? Above, PageMessage? UnderField) Alert(string? text) =>
        text is not null && PageTexts.IsOfField(text) ? (null, Message(text)) : (Message(text), null);
}
