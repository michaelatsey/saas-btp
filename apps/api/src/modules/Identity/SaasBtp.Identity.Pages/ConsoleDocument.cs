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
public sealed record ConsoleDocument(
    string Title,
    string Heading,
    string Lead,
    string Script,
    string Action,
    string Button,
    string Failure,
    string? Success);
