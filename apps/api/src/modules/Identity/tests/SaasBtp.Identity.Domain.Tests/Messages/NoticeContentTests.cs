using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// A notice kept until it is sent (#275): its content, taken from a message of section 7 and restored from
/// what was stored, renders the very text, subject and footer of the message it was taken from, for each
/// of the twelve notices whose text carries no secret. The two notices with the stop link, the self-service recovery's and
/// the assisted one's (#286), are kept without their link, which each send gives (#281, ADR-ARCH-077); the codes are never kept.
/// </summary>
public sealed class NoticeContentTests
{
    private static readonly MessageSettings Settings =
        MessageSettings.Create("Plateforme", "+2252722204000", "operateur@sentinel.ci", "https://id.btp.ci").Value;

    private static readonly DateTimeOffset Requested = new(2026, 12, 5, 9, 30, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Effective = Requested.AddDays(7);

    private static Contact Phone => Readers.InStaging().Read("+2250747318432").Value;

    private static Contact Address => Readers.InStaging().Read("Awa.Kone@exemple.ci").Value;

    public static TheoryData<string> Notices() => new(KeptNotices().Keys);

    [Fact]
    public void TheTwelveNoticesWithoutASecretAndTheTwoStopLinkNoticesAreKept()
    {
        Assert.Equal(
            [
                MessageKind.ContactAdded, MessageKind.ContactRemoved, MessageKind.ContactChanged,
                MessageKind.FactorRegistered, MessageKind.FactorReplaced, MessageKind.FactorRemoved,
                MessageKind.RecoveryRequestedWithStopLink, MessageKind.RecoveryRequestedCancelOnly, MessageKind.AssistedRecoveryRequested,
                MessageKind.RecoveryTookEffect,
                MessageKind.RecoveryStopped, MessageKind.RecoveryCancelled, MessageKind.RecoveryDidNotTakeEffect, MessageKind.AccountEnded,
            ],
            NoticeContent.Kinds);
        Assert.Equal(
            NoticeContent.Kinds.Where(kind => !NoticeContent.CarriesStopLinkOf(kind)).Order(),
            KeptNotices().Values.Select(message => message.Kind).Distinct().Order());
        Assert.Equal([MessageKind.RecoveryRequestedWithStopLink, MessageKind.AssistedRecoveryRequested], NoticeContent.Kinds.Where(NoticeContent.CarriesStopLinkOf));
    }

    /// <summary>
    /// ADR-ARCH-077: the stop-link notice is kept without its link, the same whether taken from its message or made
    /// before any; restored and given a link, it renders the message that carries that link.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADR_ARCH_077_TheStopLinkNoticeIsKeptWithoutItsLink(bool withAddition)
    {
        var added = withAddition ? Address : null;
        var removals = Removals.Of([Phone], factorRemoved: true);
        var link = StopLink.Create("https://id.btp.ci/stop#" + StopSecret.Draw().Text, Settings).Value;
        var message = Message.RecoveryRequestedWithStopLink(Requested, Effective, removals, added, link);

        var kept = NoticeContent.RecoveryRequestedWithStopLink(Requested, Effective, removals, added);

        Assert.Equal(NoticeContent.Of(message), kept);
        Assert.True(kept.CarriesStopLink);
        string[] names = withAddition ? ["ajouts", "date", "retraits", "échéance"] : ["date", "retraits", "échéance"];
        Assert.Equal(names, kept.Values.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(kept.Values.Values, value => value.Contains("/stop", StringComparison.Ordinal));

        var restored = NoticeContent.Restore(kept.Kind, kept.Values.ToDictionary());
        var renderer = new MessageRenderer(Settings);
        Assert.Equal(renderer.Sms(message).Text, renderer.Sms(restored.ToMessage(link)).Text);
        Assert.Equal(renderer.Email(message), renderer.Email(restored.ToMessage(link)));
    }

    /// <summary>ADR-ARCH-077, for the assisted recovery's notice (#286): kept with its two dates, rendered with the link a send gives.</summary>
    [Fact]
    public void ADR_ARCH_077_TheAssistedRecoverysNoticeIsKeptWithoutItsLink()
    {
        var link = StopLink.Create("https://id.btp.ci/stop#" + StopSecret.Draw().Text, Settings).Value;
        var message = Message.AssistedRecoveryRequested(Requested, Effective, link);

        var kept = NoticeContent.AssistedRecoveryRequested(Requested, Effective);

        Assert.Equal(NoticeContent.Of(message), kept);
        Assert.True(kept.CarriesStopLink);
        Assert.Equal(["date", "échéance"], kept.Values.Keys.Order(StringComparer.Ordinal));
        var restored = NoticeContent.Restore(kept.Kind, kept.Values.ToDictionary());
        var renderer = new MessageRenderer(Settings);
        Assert.Equal(renderer.Sms(message).Text, renderer.Sms(restored.ToMessage(link)).Text);
        Assert.Equal(renderer.Email(message), renderer.Email(restored.ToMessage(link)));
        Assert.Throws<InvalidOperationException>(() => restored.ToMessage());
    }

    [Fact]
    public void ADR_ARCH_077_ALinkIsGivenToTheStopLinkNoticeAndToNoOther()
    {
        var removals = Removals.Of([Phone], factorRemoved: false);
        var link = StopLink.Create("https://id.btp.ci/stop#" + StopSecret.Draw().Text, Settings).Value;
        var withLink = NoticeContent.RecoveryRequestedWithStopLink(Requested, Effective, removals, null);
        var cancelOnly = NoticeContent.Of(Message.RecoveryRequestedCancelOnly(Requested, Effective, removals, null));

        Assert.Throws<InvalidOperationException>(() => withLink.ToMessage());
        Assert.Throws<InvalidOperationException>(() => cancelOnly.ToMessage(link));
        Assert.Throws<InvalidOperationException>(() => NoticeContent.Restore(
            withLink.Kind, new Dictionary<string, string>(withLink.Values) { ["lien"] = link.Value }));
    }

    [Theory]
    [MemberData(nameof(Notices))]
    public void BP002_Contract7_ARestoredNoticeRendersAsTheMessageItWasTakenFrom(string name)
    {
        var message = KeptNotices()[name];
        var kept = NoticeContent.Of(message);

        var restored = NoticeContent.Restore(kept.Kind, kept.Values.ToDictionary());

        Assert.Equal(kept, restored);
        Assert.Equal(message.Kind, restored.Kind);
        var renderer = new MessageRenderer(Settings);
        Assert.Equal(renderer.Sms(message).Text, renderer.Sms(restored.ToMessage()).Text);
        Assert.Equal(renderer.Email(message), renderer.Email(restored.ToMessage()));
    }

    [Fact]
    public void ItHoldsNoRecordedContact()
    {
        var kept = NoticeContent.Of(Message.ContactRemoved(Address, Requested));

        Assert.DoesNotContain(kept.Values.Values, value => value.Contains("Awa.Kone@exemple.ci", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(kept.Values.Values, value => value.Contains("0747318432", StringComparison.Ordinal));
    }

    public static TheoryData<string> Refused() => new(["code", "stop code", "assisted request code"]);

    [Theory]
    [MemberData(nameof(Refused))]
    public void TheCodesAreNeverKept(string name)
    {
        var code = SignInCode.TryParse("48151623", out var parsed) ? parsed : throw new InvalidOperationException();
        var message = name switch
        {
            "code" => Message.Code(code),
            "stop code" => Message.StopCode(code),
            "assisted request code" => Message.AssistedRequestCode(code, RequesterPage.Create("https://id.btp.ci/assisted", Settings).Value),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        Assert.Throws<ArgumentException>(() => NoticeContent.Of(message));
        Assert.Throws<InvalidOperationException>(() => NoticeContent.Restore(message.Kind, new Dictionary<string, string> { ["date"] = "x" }));
    }

    [Fact]
    public void AStoredSetOfNamesOtherThanTheKindsIsRefused()
    {
        var kept = NoticeContent.Of(Message.ContactAdded(Phone, Requested)).Values;

        Assert.Throws<InvalidOperationException>(() => NoticeContent.Restore(MessageKind.ContactAdded, new Dictionary<string, string> { ["date"] = kept["date"] }));
        Assert.Throws<InvalidOperationException>(() => NoticeContent.Restore(
            MessageKind.ContactAdded, new Dictionary<string, string>(kept) { ["lien"] = "https://id.btp.ci/stop#x" }));
        Assert.Throws<InvalidOperationException>(() => NoticeContent.Restore(
            MessageKind.ContactAdded, new Dictionary<string, string>(kept) { ["contact"] = " " }));
        Assert.Throws<InvalidOperationException>(() => NoticeContent.Restore(
            MessageKind.FactorRegistered, new Dictionary<string, string>(kept)));
    }

    /// <summary>Each notice kept, under a name: those that may add a contact with and without the addition.</summary>
    private static Dictionary<string, Message> KeptNotices()
    {
        var removals = Removals.Of([Phone], factorRemoved: true);
        return new Dictionary<string, Message>(StringComparer.Ordinal)
        {
            ["contact added"] = Message.ContactAdded(Phone, Requested),
            ["contact removed"] = Message.ContactRemoved(Address, Requested),
            ["contact changed"] = Message.ContactChanged(Address, Requested),
            ["factor registered"] = Message.FactorRegistered(Requested),
            ["factor replaced"] = Message.FactorReplaced(Requested),
            ["factor removed"] = Message.FactorRemoved(Requested),
            ["recovery requested, cancel only"] = Message.RecoveryRequestedCancelOnly(Requested, Effective, removals, null),
            ["recovery requested, cancel only, with an addition"] = Message.RecoveryRequestedCancelOnly(Requested, Effective, removals, Address),
            ["recovery took effect"] = Message.RecoveryTookEffect(Requested, removals, null),
            ["recovery took effect, with an addition"] = Message.RecoveryTookEffect(Requested, removals, Address),
            ["recovery stopped"] = Message.RecoveryStopped(Requested),
            ["recovery cancelled"] = Message.RecoveryCancelled(Requested),
            ["recovery did not take effect"] = Message.RecoveryDidNotTakeEffect(Requested),
            ["account ended"] = Message.AccountEnded(Phone, Requested),
        };
    }
}
