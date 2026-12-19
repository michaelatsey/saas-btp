using System.Reflection;
using SaasBtp.Identity.Features.CheckPage;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The Turnstile check page's texts (#317) are those of contract.md section 7, which makes every French text
/// normative (ADR-ARCH-045 decision 6; #468).
/// </summary>
public class CheckPageTextsTests
{
    private const string CheckPageRow = "Check page";
    private const string TurnstileRefusedRow = "Turnstile refused";

    [Fact]
    public void TheTitleTheLeadAndTheButtonAreTheContracts() =>
        Assert.Equal(ContractScreenTexts.Of(CheckPageRow), [CheckPageTexts.Title, CheckPageTexts.Lead, CheckPageTexts.Continue]);

    [Fact]
    public void TheFailedChecksTextIsTheContractsTurnstileRefused() =>
        Assert.Equal(ContractScreenTexts.Of(TurnstileRefusedRow), [CheckPageTexts.CheckFailed]);

    [Fact]
    public void ThePageHasNoTextTheContractDoesNotList()
    {
        var texts = typeof(CheckPageTexts)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(field => (string)field.GetValue(null)!);

        Assert.Equal(
            ContractScreenTexts.Of(CheckPageRow).Concat(ContractScreenTexts.Of(TurnstileRefusedRow)).Order(StringComparer.Ordinal),
            texts.Order(StringComparer.Ordinal));
    }
}
