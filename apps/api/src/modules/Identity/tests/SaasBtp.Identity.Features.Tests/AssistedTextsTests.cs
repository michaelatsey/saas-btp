using System.Text;
using System.Text.RegularExpressions;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.Recoveries.Assisted;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The texts of an assisted recovery's two pages (#286): the requester's two answers after a correct code are contract.md
/// §3.4's, the answers shared with the sign-in are section 7's, and the console's script posts the check's token in a body only.
/// </summary>
public partial class AssistedTextsTests
{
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

    /// <summary>A code not accepted reads as it does at sign-in, a wait's end rounded up to the minute.</summary>
    [Fact]
    public void ARefusedCodeShowsTheContractsTextOfItsRefusal()
    {
        Assert.Equal(ContractScreenTexts.Of("Wrong code"), [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Wrong())]);
        Assert.Equal(ContractScreenTexts.Of("Expired, used or replaced code"), [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Expired())]);
        Assert.Equal(Dated("Contact locked"), [AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Locked(At))]);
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
