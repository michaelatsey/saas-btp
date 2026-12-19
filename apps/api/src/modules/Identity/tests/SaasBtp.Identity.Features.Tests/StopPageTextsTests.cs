using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The stop page's texts (#284) are those of contract.md section 7, which makes every French text normative
/// (ADR-ARCH-045 decision 6), and its script posts the link's secret in a body only (ADR-ARCH-057 decision 10).
/// </summary>
public class StopPageTextsTests
{
    private const string StopPageRow = "Stop page";

    private const string TookEffectRow = "Récupération déjà effectuée";

    private static readonly DateTimeOffset At = new(2050, 8, 1, 8, 0, 30, TimeSpan.Zero);

    private static readonly MessageSettings Settings =
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", "https://id.saasbtp.ci").Value;

    [Fact]
    public void ThePagesTextsAreTheContractsInItsOrder() =>
        Assert.Equal(
            ContractScreenTexts.Of(StopPageRow),
            [
                StopPageTexts.Title, StopPageTexts.Lead, StopPageTexts.SendCode, StopPageTexts.CodeLabel, StopPageTexts.Stop,
                StopPageTexts.FactorLead, StopPageTexts.FactorLabel, StopPageTexts.StopWithFactor, StopPageTexts.CodeSent,
                StopPageTexts.CodeNotSent, StopPageTexts.Stopped, StopPageTexts.NothingToStop, StopPageTexts.Failure,
                StopPageTexts.Retry, StopPageTexts.Opening,
            ]);

    [Fact]
    public void ARecoveryThatTookEffectShowsTheContractsTextWithItsDate() =>
        Assert.Equal(
            [StopPageTexts.TookEffect],
            ContractScreenTexts.Of(TookEffectRow).Select(text => text.Replace("a déjà pris effet.", "a déjà pris effet le {date}.", StringComparison.Ordinal)));

    [Fact]
    public void ThePageHasNoTextTheContractDoesNotList()
    {
        var texts = typeof(StopPageTexts)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(field => (string)field.GetValue(null)!);

        Assert.Equal(
            ContractScreenTexts.Of(StopPageRow).Append(StopPageTexts.TookEffect).Append(StopPageTexts.TookEffectHeading).Order(StringComparer.Ordinal),
            texts.Order(StringComparer.Ordinal));
    }

    /// <summary>The answers the page shares with the sign-in pages show their rows' texts, a wait's end rounded up to the minute.</summary>
    [Fact]
    public void ARefusedCodeShowsTheContractsTextOfItsRefusal()
    {
        Assert.Equal(ContractScreenTexts.Of("Wrong code"), [StopPageTexts.Of(new StopPageAnswer.WrongCode(), Settings)]);
        Assert.Equal(ContractScreenTexts.Of("Expired, used or replaced code"), [StopPageTexts.Of(new StopPageAnswer.ExpiredCode(), Settings)]);
        Assert.Equal(Dated("Too many code requests"), [StopPageTexts.Of(new StopPageAnswer.TooSoon(At), Settings)]);
        Assert.Equal(Dated("Contact locked"), [StopPageTexts.Of(new StopPageAnswer.FactorWaits(At), Settings)]);

        static IEnumerable<string> Dated(string row) =>
            ContractScreenTexts.Of(row).Select(text => text.Replace("{date}", "01/08/2050 à 08:01 GMT", StringComparison.Ordinal));
    }

    /// <summary>The script gives the secret to the body of its posts alone, to three fixed paths of the host, and reads no query.</summary>
    [Fact]
    public void TheScriptPostsTheSecretInABodyOnly()
    {
        var script = Encoding.UTF8.GetString(StopPageScript.Bytes);

        Assert.Contains("body: JSON.stringify(body)", script, StringComparison.Ordinal);
        Assert.Contains("post(path, { secret, ...body })", script, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(script, @"fetch\("));
        Assert.Equal(["/stop/notice", "/stop/code", "/stop", "/stop"], Regex.Matches(script, @"\b(?:post|run)\(""([^""]+)""").Select(match => match.Groups[1].Value));
        Assert.All(["innerHTML", "eval(", "location.search", "document.cookie", "localStorage", "http"], text => Assert.DoesNotContain(text, script, StringComparison.Ordinal));
    }
}
