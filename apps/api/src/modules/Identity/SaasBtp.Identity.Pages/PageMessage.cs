namespace SaasBtp.Identity.Pages;

/// <summary>A text of a page and the status it is drawn with (ADR-ARCH-091), as <see cref="MessageView"/> renders it.</summary>
/// <param name="Text">The text.</param>
/// <param name="Status">Its status, <c>neutral</c>, <c>success</c>, <c>warning</c> or <c>destructive</c>, or null for a plain text.</param>
/// <param name="Word">The word shown with the icon, or null when the text itself says it.</param>
public sealed record PageMessage(string Text, string? Status, string? Word);
