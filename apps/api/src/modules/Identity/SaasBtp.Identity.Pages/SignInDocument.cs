namespace SaasBtp.Identity.Pages;

/// <summary>
/// One sign-in page (#318), as <see cref="SignInPageView"/> renders it: every text already chosen and
/// filled by the module, so that the components hold the markup only.
/// </summary>
/// <param name="Frame">What surrounds the page.</param>
/// <param name="Step">The word above the heading.</param>
/// <param name="Title">The document's title and the page's heading.</param>
/// <param name="WidgetScript">The address of Cloudflare's widget script, on the page that shows the widget only.</param>
/// <param name="Alert">A notice, shown first as an alert.</param>
/// <param name="Lead">A paragraph shown before the forms.</param>
/// <param name="Forms">The page's forms, in order.</param>
/// <param name="Footer">The paragraph that ends every page.</param>
public sealed record SignInDocument(
    PageFrame Frame,
    string Step,
    string Title,
    string? WidgetScript,
    PageMessage? Alert,
    PageMessage? Lead,
    IReadOnlyList<SignInForm> Forms,
    string Footer);

/// <summary>A form of a sign-in page: its hidden fields first, then its own field, the widget and its button.</summary>
/// <param name="Action">The path the form posts to.</param>
/// <param name="Hidden">The hidden fields, in order.</param>
/// <param name="Contact">The contact field, on the contact step.</param>
/// <param name="Code">The code field, on the code step.</param>
/// <param name="Widget">Cloudflare's widget, on the contact step.</param>
/// <param name="Button">The submit button's caption.</param>
public sealed record SignInForm(
    string Action,
    IReadOnlyList<KeyValuePair<string, string>> Hidden,
    ContactField? Contact,
    CodeField? Code,
    TurnstileField? Widget,
    string Button);

/// <summary>The contact field.</summary>
/// <param name="Label">Its label.</param>
/// <param name="Value">The contact entered, shown again.</param>
/// <param name="Error">What is wrong with it, shown under the field, or null.</param>
public sealed record ContactField(string Label, string? Value, PageMessage? Error);

/// <summary>The code field.</summary>
/// <param name="Label">Its label.</param>
/// <param name="Error">What is wrong with the code entered, shown under the field, or null.</param>
public sealed record CodeField(string Label, PageMessage? Error);

/// <summary>Cloudflare's widget.</summary>
/// <param name="SiteKey">The widget's public key.</param>
/// <param name="Action">The action the widget's token is bound to.</param>
public sealed record TurnstileField(string SiteKey, string Action);
