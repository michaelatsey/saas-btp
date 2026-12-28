namespace SaasBtp.Identity.Pages;

/// <summary>
/// The stop page of a pending recovery's notice (contract.md §3.3, ADR-ARCH-080): its texts. Everything else is the
/// answers' of the host, which the page's script shows.
/// </summary>
/// <param name="Frame">What surrounds the page.</param>
/// <param name="Step">The word above the heading.</param>
/// <param name="Title">The document's title and the page's heading.</param>
/// <param name="Lead">What the page is for.</param>
/// <param name="Script">The path of the page's script.</param>
/// <param name="SendCode">The button that sends a stop code.</param>
/// <param name="CodeLabel">The label of the stop code's field.</param>
/// <param name="Stop">The button that stops with it.</param>
/// <param name="FactorLead">What a code of the stronger factor does here.</param>
/// <param name="FactorLabel">The label of its field.</param>
/// <param name="StopWithFactor">The button that stops with it.</param>
/// <param name="Failure">What the script shows when the host gives no answer.</param>
/// <param name="Retry">The button that asks the host again what the link names, when it gave no answer.</param>
/// <param name="ErrorWord">The word of what the script says under a field.</param>
/// <param name="Opening">What shows until the script has an answer, so also when no script runs.</param>
/// <param name="Statuses">Every status the script draws an answer with, and its word or null.</param>
public sealed record StopDocument(
    PageFrame Frame,
    string Step,
    string Title,
    string Lead,
    string Script,
    string SendCode,
    string CodeLabel,
    string Stop,
    string FactorLead,
    string FactorLabel,
    string StopWithFactor,
    string Failure,
    string Retry,
    string ErrorWord,
    PageMessage Opening,
    IReadOnlyList<KeyValuePair<string, string?>> Statuses);
