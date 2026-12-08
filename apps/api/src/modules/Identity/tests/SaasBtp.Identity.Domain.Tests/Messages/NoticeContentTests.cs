using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// A notice kept until it is sent (#275): its content, taken from a message of section 7 and restored from
/// what was stored, renders the very text, subject and footer of the message it was taken from, for each
/// of the twelve notices whose text carries no secret; the two notices with the stop link and the codes
/// are never kept.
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
    public void TheTwelveNoticesWithoutASecretAreKept()
    {
        Assert.Equal(
            [
                MessageKind.ContactAdded, MessageKind.ContactRemoved, MessageKind.ContactChanged,
                MessageKind.FactorRegistered, MessageKind.FactorReplaced, MessageKind.FactorRemoved,
                MessageKind.RecoveryRequestedCancelOnly, MessageKind.RecoveryTookEffect, MessageKind.RecoveryStopped,
                MessageKind.RecoveryCancelled, MessageKind.RecoveryDidNotTakeEffect, MessageKind.AccountEnded,
            ],
            NoticeContent.Kinds);
        Assert.Equal(NoticeContent.Kinds.Order(), KeptNotices().Values.Select(message => message.Kind).Distinct().Order());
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

    public static TheoryData<string> Refused() => new(["code", "stop code", "recovery with the stop link", "assisted recovery", "assisted request code"]);

    [Theory]
    [MemberData(nameof(Refused))]
    public void TheCodesAndTheNoticesWithTheStopLinkAreNeverKept(string name)
    {
        var code = SignInCode.TryParse("48151623", out var parsed) ? parsed : throw new InvalidOperationException();
        var link = StopLink.Create("https://id.btp.ci/stop#se~cret", Settings).Value;
        var message = name switch
        {
            "code" => Message.Code(code),
            "stop code" => Message.StopCode(code),
            "recovery with the stop link" => Message.RecoveryRequestedWithStopLink(Requested, Effective, Removals.Of([Phone], factorRemoved: false), null, link),
            "assisted recovery" => Message.AssistedRecoveryRequested(Requested, Effective, link),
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
