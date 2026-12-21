using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The texts the sign-in pages show for a contact a pending recovery suspends, and after the stop at sign-in (#331), are
/// those of contract.md section 7, which makes every French text normative (ADR-ARCH-045 decision 6).
/// </summary>
public class SignInPageTextsTests
{
    /// <summary>
    /// The « Contact suspended » row: its text, its button, then the two answers after the stop, which are the stop page's
    /// own constants and no copy of them.
    /// </summary>
    [Fact]
    public void TheSuspendedContactsTextsAreTheContractsInItsOrder() =>
        Assert.Equal(
            ContractScreenTexts.Of("Contact suspended"),
            [SignInPageTexts.Suspended, StopPageTexts.Stop, StopPageTexts.Stopped, StopPageTexts.NothingToStop]);

    /// <summary>
    /// The « Récupération déjà effectuée » row as the sign-in pages show it, with no date: the stop page's constant is pinned
    /// to the same row with its date (<c>StopPageTextsTests</c>), so neither can drift from the other.
    /// </summary>
    [Fact]
    public void ARecoveryThatTookEffectShowsTheContractsTextWithNoDate() =>
        Assert.Equal(ContractScreenTexts.Of(StopPageTexts.TookEffectHeading), [SignInPageTexts.TookEffect]);
}
