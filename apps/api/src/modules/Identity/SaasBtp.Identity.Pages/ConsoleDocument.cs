namespace SaasBtp.Identity.Pages;

/// <summary>
/// A page of the operator console (ADR-ARCH-074 decision 7): a heading, a lead, and the one button the console's
/// script acts on, its action named for the script.
/// </summary>
/// <param name="Title">The document's title.</param>
/// <param name="Heading">The page's heading.</param>
/// <param name="Lead">The sentence under it.</param>
/// <param name="Script">The path of the console's script.</param>
/// <param name="Action">What the button does, for the script: <c>sign-in</c>, <c>enrol</c> or <c>sign-out</c>.</param>
/// <param name="Button">The button's text.</param>
/// <param name="Failure">What the script shows when the action fails.</param>
/// <param name="Success">What the script shows when the action succeeds without leaving the page, if anything.</param>
/// <param name="Links">The operations the page links to, if any.</param>
public sealed record ConsoleDocument(
    string Title,
    string Heading,
    string Lead,
    string Script,
    string Action,
    string Button,
    string Failure,
    string? Success,
    IReadOnlyList<ConsoleLink>? Links = null);

/// <summary>A link of a console page to one of its operations.</summary>
/// <param name="Path">The operation's address.</param>
/// <param name="Text">The link's text.</param>
public sealed record ConsoleLink(string Path, string Text);

/// <summary>
/// The console's page that records an assisted request (contract.md §3.4; #286): a link to the Turnstile check page, then the
/// fields, which the console's script enables once the check page has returned a token, and posts.
/// </summary>
/// <param name="Title">The document's title.</param>
/// <param name="Heading">The page's heading.</param>
/// <param name="Lead">What the operator does.</param>
/// <param name="Script">The path of the console's script.</param>
/// <param name="CheckPath">The check page's address, with this page as its return.</param>
/// <param name="Check">The text of the link to it.</param>
/// <param name="FormerLabel">The label of the former contact.</param>
/// <param name="NewLabel">The label of the new contact.</param>
/// <param name="RequesterLabel">The label of who asks.</param>
/// <param name="RequesterMaxLength">The longest name.</param>
/// <param name="Button">The button's text.</param>
/// <param name="Failure">What the script shows when the host gives no answer.</param>
public sealed record AssistedConsoleDocument(
    string Title,
    string Heading,
    string Lead,
    string Script,
    string CheckPath,
    string Check,
    string FormerLabel,
    string NewLabel,
    string RequesterLabel,
    int RequesterMaxLength,
    string Button,
    string Failure);

/// <summary>
/// The console's page that records a dispute (contract.md §3.4, TSK-8; #288): the notice named by the contact that received
/// it, its subject and the <c>{date}</c> it shows, what the person reported and the path they are directed to. The
/// console's script posts the fields and opens the recorded dispute.
/// </summary>
/// <param name="Title">The document's title.</param>
/// <param name="Heading">The page's heading.</param>
/// <param name="Lead">What the operator does.</param>
/// <param name="Script">The path of the console's script.</param>
/// <param name="ContactLabel">The label of the contact.</param>
/// <param name="SubjectLabel">The label of the subject.</param>
/// <param name="Subjects">The subjects offered, each once.</param>
/// <param name="DateLabel">The label of the date.</param>
/// <param name="ReportedLabel">The label of what the person reported.</param>
/// <param name="ReportedMaxLength">The longest report.</param>
/// <param name="PathLabel">The legend of the paths.</param>
/// <param name="Paths">The paths offered.</param>
/// <param name="Button">The button's text.</param>
/// <param name="Failure">What the script shows when the host gives no answer.</param>
public sealed record DisputeConsoleDocument(
    string Title,
    string Heading,
    string Lead,
    string Script,
    string ContactLabel,
    string SubjectLabel,
    IReadOnlyList<string> Subjects,
    string DateLabel,
    string ReportedLabel,
    int ReportedMaxLength,
    string PathLabel,
    IReadOnlyList<DisputePathOption> Paths,
    string Button,
    string Failure);

/// <summary>A path the dispute form offers.</summary>
/// <param name="Token">What the form posts.</param>
/// <param name="Text">What the operator reads, and tells the person.</param>
public sealed record DisputePathOption(string Token, string Text);

/// <summary>
/// The console's read of a recorded dispute (ADR-ARCH-050 decision 2; #288): the dispute, then the notices of the account
/// its notice names, and of no other, each recipient masked as in contract.md section 7, with their delivery statuses.
/// Static HTML, no script.
/// </summary>
/// <param name="Title">The document's title.</param>
/// <param name="Heading">The page's heading.</param>
/// <param name="Facts">The dispute's facts, each a label and its value.</param>
/// <param name="NoticesHeading">The heading of the notices' table.</param>
/// <param name="Columns">The table's column headings.</param>
/// <param name="Notices">The table's rows, each a cell per column.</param>
/// <param name="Back">The link back to the shell.</param>
public sealed record DisputeReadDocument(
    string Title,
    string Heading,
    IReadOnlyList<ConsoleFact> Facts,
    string NoticesHeading,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Notices,
    ConsoleLink Back);

/// <summary>A fact a console page shows: a label and its value.</summary>
/// <param name="Label">What the value is.</param>
/// <param name="Value">The value, as text.</param>
public sealed record ConsoleFact(string Label, string Value);
