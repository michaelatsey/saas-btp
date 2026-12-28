using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The status each text of the pages is drawn with (ADR-ARCH-091; design/field-interface-rules.md, rule 5), read from the text
/// alone, and the same on the stop page, whose script draws it from the outcome.
/// </summary>
public sealed partial class PageTextsTests
{
    private static readonly DateTimeOffset At = new(2050, 8, 1, 8, 0, 30, TimeSpan.Zero);

    private static readonly MessageSettings Settings =
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", "https://id.saasbtp.ci").Value;

    [Fact]
    public void ARefusalIsAnErrorOrAWarningWithItsWord()
    {
        string[] errors =
        [
            SignInPageTexts.NotUsable, SignInPageTexts.CheckFailed, CheckPageTexts.CheckFailed, SignInPageTexts.WrongCode, SignInPageTexts.HeldByAnother,
            StopPageTexts.CodeNotSent, StopPageTexts.Failure, AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.NewContactRefused()),
        ];
        string[] warnings =
        [
            SignInPageTexts.Of(new Notice(SignInPageTexts.TooManyRequests, At)), SignInPageTexts.Of(new Notice(SignInPageTexts.Locked, At)),
            SignInPageTexts.ExpiredCode, SignInPageTexts.NoLongerValid, SignInPageTexts.Suspended, SignInPageTexts.PhoneOnly,
            SignInPageTexts.Fill(SignInPageTexts.TookEffect, Settings, null), StopPageTexts.Of(new StopPageAnswer.TookEffect(At), Settings),
            AssistedPageTexts.Of(new ConfirmAssistedRequestOutcome.Locked(At)),
        ];

        Assert.All(errors, text => Assert.Equal((text, "destructive", "Erreur"), Drawn(text)));
        Assert.All(warnings, text => Assert.Equal((text, "warning", "Attention"), Drawn(text)));
    }

    [Fact]
    public void OnlyWhatIsWrongWithAnEntryIsShownUnderItsField()
    {
        Assert.All([SignInPageTexts.NotUsable, SignInPageTexts.HeldByAnother, SignInPageTexts.WrongCode], text => Assert.True(PageTexts.IsOfField(text), text));
        Assert.All(
            [
                "", SignInPageTexts.CheckFailed, CheckPageTexts.CheckFailed, SignInPageTexts.ExpiredCode, StopPageTexts.Failure, StopPageTexts.CodeNotSent,
                SignInPageTexts.Of(new Notice(SignInPageTexts.Locked, At)), AssistedPageTexts.NewContactRefused,
            ],
            text => Assert.False(PageTexts.IsOfField(text), text));
    }

    [Fact]
    public void AConfirmationAndANeutralStateAddNoWordAndAnInstructionHasNoStatus()
    {
        Assert.All([StopPageTexts.CodeSent, StopPageTexts.Stopped, AssistedPageTexts.Recorded], text => Assert.Equal((text, "success", null), Drawn(text)));
        Assert.All([StopPageTexts.Opening, StopPageTexts.NothingToStop], text => Assert.Equal((text, "neutral", null), Drawn(text)));
        Assert.All(
            [
                "", StopPageTexts.Lead, CheckPageTexts.Lead, AssistedPageTexts.Lead, SignInPageTexts.SecondContactOffered, SignInPageTexts.AddingContact,
                SignInPageTexts.Fill(SignInPageTexts.CreationQuestion, Settings, "a***@example.ci"), SignInPageTexts.Fill(SignInPageTexts.Alternatives, Settings, null),
            ],
            text => Assert.Equal((text, null, null), Drawn(text)));
    }

    /// <summary>The stop page's script draws every outcome the host names, and its own failure, as the text shown is.</summary>
    [Fact]
    public void TheStopPagesScriptDrawsEachOutcomeAsItsText()
    {
        StopPageAnswer[] answers =
        [
            new StopPageAnswer.Pending(true), new StopPageAnswer.TookEffect(At), new StopPageAnswer.NothingToStop(), new StopPageAnswer.CodeSent(),
            new StopPageAnswer.CodeNotSent(), new StopPageAnswer.TooSoon(At), new StopPageAnswer.Stopped(), new StopPageAnswer.WrongCode(),
            new StopPageAnswer.ExpiredCode(), new StopPageAnswer.FactorWaits(At),
        ];
        Assert.Equal(typeof(StopPageAnswer).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public).Length, answers.Length);
        var expected = answers
            .Select(answer => (Outcome: StopPageEndpoint.OutcomeOf(answer), Status: PageTexts.StatusOf(StopPageTexts.Of(answer, Settings))))
            .Append(("failed", PageTexts.StatusOf(StopPageTexts.Failure)))
            .Where(drawn => drawn.Item2 is not null);

        var statuses = Statuses().Match(Encoding.UTF8.GetString(StopPageScript.Bytes)).Groups[1].Value;
        Assert.Equal(
            expected.Order(),
            Entry().Matches(statuses).Select(match => (match.Groups[1].Value, (string?)match.Groups[2].Value)).Order());
    }

    private static (string Text, string? Status, string? Word) Drawn(string text)
    {
        var status = PageTexts.StatusOf(text);
        return (text, status, PageTexts.WordOf(status));
    }

    [GeneratedRegex(@"const statuses = \{([^}]*)\}")]
    private static partial Regex Statuses();

    [GeneratedRegex(@"(\w+): ""(\w+)""")]
    private static partial Regex Entry();
}
