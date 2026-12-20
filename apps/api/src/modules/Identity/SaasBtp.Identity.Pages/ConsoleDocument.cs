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
/// <param name="Link">The address of the operation the page links to, if any.</param>
/// <param name="LinkText">The link's text; null with <paramref name="Link"/>.</param>
public sealed record ConsoleDocument(
    string Title,
    string Heading,
    string Lead,
    string Script,
    string Action,
    string Button,
    string Failure,
    string? Success,
    string? Link = null,
    string? LinkText = null);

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
