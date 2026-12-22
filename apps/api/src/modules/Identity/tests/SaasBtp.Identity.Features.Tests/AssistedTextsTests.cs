using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.Pages;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The texts of an assisted recovery's two pages (#286): the requester's two answers after a correct code are contract.md
/// §3.4's, every text of either page is section 7's (#513), the answers shared with the sign-in included, and the console's
/// script posts the check's token in a body only.
/// </summary>
public partial class AssistedTextsTests
{
    private const string RequesterRow = "Requester's page";

    private const string ConsoleRow = "Console's assisted request";

    /// <summary>What the names of <see cref="ConsolePageTexts"/>' texts for the console's other pages start with.</summary>
    private static readonly string[] OtherConsolePages = ["SignIn", "SignOut", "Enrol", "Shell", "Dispute"];

    private static readonly DateTimeOffset At = new(2050, 8, 1, 8, 0, 30, TimeSpan.Zero);

    [Fact]
    public void BP002_Contract3_4_TheRequestersPageAnswersACorrectCodeWithTheContractsTexts()
    {
        var contract = Regex.Replace(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BP-002-contract.md")), @"\s+", " ");
        var answers = PageAnswers().Matches(contract).Select(match => match.Groups[1].Value);

        Assert.Equal(
            answers,
            [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.NewContactRefused()), AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Recorded())]);
    }

    [Fact]
    public void TheRequestersPagesTextsAreTheContractsInItsOrder() =>
        Assert.Equal(
            ContractScreenTexts.Of(RequesterRow),
            [
                AssistedPageTexts.Title, AssistedPageTexts.Lead, AssistedPageTexts.ContactLabel, SignInPageTexts.CodeLabel,
                SignInPageTexts.Verify, AssistedPageTexts.Recorded, AssistedPageTexts.NewContactRefused,
            ]);

    [Fact]
    public void TheConsolesAssistedRequestsTextsAreTheContractsInItsOrder() =>
        Assert.Equal(
            ContractScreenTexts.Of(ConsoleRow),
            [
                ConsolePageTexts.Title, ConsolePageTexts.AssistedHeading, ConsolePageTexts.AssistedLead, ConsolePageTexts.AssistedCheck,
                ConsolePageTexts.AssistedFormer, ConsolePageTexts.AssistedNew, ConsolePageTexts.AssistedRequester,
                ConsolePageTexts.AssistedButton, ConsolePageTexts.AssistedRecorded, ConsolePageTexts.FormerNotUsable,
                ConsolePageTexts.NewNotUsable, ConsolePageTexts.RequesterNotUsable, ConsolePageTexts.CodeNotSent,
                ConsolePageTexts.AssistedFailure,
            ]);

    /// <summary>A text added to either page is reported until the contract lists it.</summary>
    [Fact]
    public void NeitherPageHasATextTheContractDoesNotList()
    {
        Assert.Empty(Texts(typeof(AssistedPageTexts), _ => true).Except(ContractScreenTexts.Of(RequesterRow)));
        Assert.Empty(
            Texts(typeof(ConsolePageTexts), name => !OtherConsolePages.Any(page => name.StartsWith(page, StringComparison.Ordinal)))
                .Except(ContractScreenTexts.Of(ConsoleRow)));

        static IEnumerable<string> Texts(Type texts, Func<string, bool> named) =>
            texts.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(field => field.IsLiteral && named(field.Name))
                .Select(field => (string)field.GetRawConstantValue()!);
    }

    /// <summary>A code not accepted reads as it does at sign-in, a wait's end rounded up to the minute.</summary>
    [Fact]
    public void ARefusedCodeShowsTheContractsTextOfItsRefusal()
    {
        Assert.Equal(ContractScreenTexts.Of("Wrong code"), [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Wrong())]);
        Assert.Equal(ContractScreenTexts.Of("Expired, used or replaced code"), [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Expired())]);
        Assert.Equal(Dated("Contact locked"), [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Locked(At))]);
        Assert.Equal(ContractScreenTexts.Of("Turnstile refused"), [ConsolePageTexts.Of(new RequestAssistedRecoveryAnswer.CheckFailed())]);
        Assert.Equal(Dated("Too many code requests"), [ConsolePageTexts.Of(new RequestAssistedRecoveryAnswer.TooManyRequests(At))]);

        static IEnumerable<string> Dated(string row) =>
            ContractScreenTexts.Of(row).Select(text => text.Replace("{date}", "01/08/2050 à 08:01 GMT", StringComparison.Ordinal));
    }

    /// <summary>The token leaves the address before anything else, goes to one fixed path in a body, and serves one request.</summary>
    [Fact]
    public void TheConsolesScriptPostsTheChecksTokenInABodyOnce()
    {
        var script = Encoding.UTF8.GetString(ConsoleScript.Bytes);

        Assert.Contains("history.replaceState", script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("history.replaceState", StringComparison.Ordinal) < script.IndexOf("post(\"/console/assisted\"", StringComparison.Ordinal));
        Assert.Contains("turnstileToken: spent", script, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(script, @"fetch\("));
        Assert.All(["innerHTML", "eval(", "location.search", "document.cookie", "localStorage"], text => Assert.DoesNotContain(text, script, StringComparison.Ordinal));
    }

    [GeneratedRegex("the page answers « (.+?) »")]
    private static partial Regex PageAnswers();
}
