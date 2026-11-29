using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The texts the module renders are contract.md section 7's, which is normative (ADR-ARCH-045 decision
/// 6, ADR-ARCH-048, Consequences): each is compared with the contract itself, so that a text changed
/// in one and not the other fails.
/// </summary>
public sealed class MessageTextsTests
{
    [Fact]
    public void BP002_Contract7_TheSmsTableHasOneRowPerKind()
    {
        Assert.Equal(17, ContractMessages.SmsRows().Count);
        Assert.Equal(Enum.GetValues<MessageKind>().Order(), ContractMessages.Order.Order());
    }

    public static TheoryData<MessageKind> Kinds() => new(ContractMessages.Order);

    [Theory]
    [MemberData(nameof(Kinds))]
    public void BP002_Contract7_EachSmsTextIsTheContracts(MessageKind kind)
    {
        Assert.Equal(ContractMessages.Sms(kind).Text, MessageTexts.Sms(kind));
    }

    public static readonly TheoryData<MessageKind, string> Subjects = new()
    {
        { MessageKind.Code, "Votre code" },
        { MessageKind.StopCode, "Code d'arrêt" },
        { MessageKind.ContactAdded, "Contact ajouté" },
        { MessageKind.ContactRemoved, "Contact retiré" },
        { MessageKind.ContactChanged, "Contact remplacé" },
        { MessageKind.FactorRegistered, "Codes de secours créés" },
        { MessageKind.FactorReplaced, "Codes de secours remplacés" },
        { MessageKind.FactorRemoved, "Codes de secours supprimés" },
        { MessageKind.RecoveryRequestedWithStopLink, "Récupération demandée" },
        { MessageKind.RecoveryRequestedCancelOnly, "Récupération demandée" },
        { MessageKind.AssistedRecoveryRequested, "Récupération assistée demandée" },
        { MessageKind.RecoveryTookEffect, "Récupération effectuée" },
        { MessageKind.RecoveryStopped, "Récupération arrêtée" },
        { MessageKind.RecoveryCancelled, "Récupération annulée" },
        { MessageKind.RecoveryDidNotTakeEffect, "Récupération sans effet" },
        { MessageKind.AccountEnded, "Compte fermé" },
        { MessageKind.AssistedRequestCode, "Code de récupération assistée" },
    };

    [Theory]
    [MemberData(nameof(Subjects))]
    public void BP002_Contract7_EachSubjectIsTheContracts(MessageKind kind, string subject)
    {
        Assert.Equal(subject, MessageTexts.Subject(kind));
        Assert.Equal(ContractMessages.Subject(kind), MessageTexts.Subject(kind));
    }

    [Fact]
    public void BP002_Contract7_SixteenSubjectsForSeventeenKinds()
    {
        Assert.Equal(16, Enum.GetValues<MessageKind>().Select(MessageTexts.Subject).Distinct().Count());
    }

    [Fact]
    public void BP002_Contract7_TheFootersAndTheStopLinkSentenceAreTheContracts()
    {
        Assert.Equal(MessageTexts.NoticeFooter, ContractMessages.NoticeFooter);
        Assert.Equal(MessageTexts.CodeFooter, ContractMessages.CodeFooter);
        Assert.Equal(MessageTexts.StopLinkSentence, ContractMessages.StopLinkSentence);
        Assert.StartsWith("Vous recevez ce message parce que cette adresse", MessageTexts.NoticeFooter, StringComparison.Ordinal);
        Assert.StartsWith("Vous recevez ce message parce qu'un code", MessageTexts.CodeFooter, StringComparison.Ordinal);
        Assert.StartsWith("Le lien ouvre une page", MessageTexts.StopLinkSentence, StringComparison.Ordinal);
    }
}
