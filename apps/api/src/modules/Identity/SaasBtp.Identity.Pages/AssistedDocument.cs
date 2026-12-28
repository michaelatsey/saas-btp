namespace SaasBtp.Identity.Pages;

/// <summary>
/// The page on which an assisted recovery's requester proves the new contact (contract.md §3.4; #286): its answer, if a code
/// was entered, then its form, unless the answer ends the request.
/// </summary>
/// <param name="Frame">What surrounds the page.</param>
/// <param name="Step">The word above the heading.</param>
/// <param name="Title">The document's title and the page's heading.</param>
/// <param name="Answer">What the code came to, or null when the page is opened.</param>
/// <param name="Form">The form, or null when there is nothing more to enter.</param>
public sealed record AssistedDocument(PageFrame Frame, string Step, string Title, PageMessage? Answer, AssistedForm? Form);

/// <summary>The form of the requester's page.</summary>
/// <param name="Action">The path it posts to.</param>
/// <param name="Lead">What the person enters, and what they tell nobody.</param>
/// <param name="ContactLabel">The label of the new contact.</param>
/// <param name="Contact">The new contact as entered before, or null.</param>
/// <param name="CodeLabel">The label of the code.</param>
/// <param name="CodeError">What is wrong with the code entered, shown under its field, or null.</param>
/// <param name="Button">The button's text.</param>
public sealed record AssistedForm(
    string Action, string Lead, string ContactLabel, string? Contact, string CodeLabel, PageMessage? CodeError, string Button);
