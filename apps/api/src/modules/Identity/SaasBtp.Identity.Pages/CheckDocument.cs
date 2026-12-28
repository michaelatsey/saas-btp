namespace SaasBtp.Identity.Pages;

/// <summary>
/// The Turnstile check page (#317), as <see cref="CheckPageView"/> renders it: every text already chosen by the
/// module, so that the components hold the markup only.
/// </summary>
/// <param name="Frame">What surrounds the page.</param>
/// <param name="Step">The word above the heading.</param>
/// <param name="Title">The document's title and the page's heading.</param>
/// <param name="WidgetScript">The address of Cloudflare's widget script.</param>
/// <param name="Alert">A notice, shown first as an alert.</param>
/// <param name="Lead">The paragraph shown before the form.</param>
/// <param name="Form">The page's one form, with the widget.</param>
public sealed record CheckDocument(
    PageFrame Frame, string Step, string Title, string WidgetScript, PageMessage? Alert, string Lead, SignInForm Form);
