using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The dispute the console records (TSK-8; contract.md §3.4; ADR-ARCH-081; #288): the subjects it offers, the entry it
/// reads, and what it passes to the store, which alone writes, and writes the dispute alone.
/// </summary>
public sealed class DisputeHandlerTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The subjects offered are the distinct e-mail subjects of contract.md section 7's notices, each once; together they
    /// label every kind a notice is kept as; « Récupération demandée » labels both kinds of a requested recovery's notice.
    /// </summary>
    [Fact]
    public void ADR_ARCH_081_EachNoticeSubjectIsOfferedOnceAndTogetherTheyLabelEveryNoticeKind()
    {
        var subjects = DisputeSubjects.All.Select(entry => entry.Subject).ToList();

        Assert.Equal(subjects.Distinct(StringComparer.Ordinal), subjects);
        Assert.Equal(13, subjects.Count);
        Assert.Equal(
            Enum.GetValues<MessageKind>().Except([MessageKind.Code, MessageKind.StopCode, MessageKind.AssistedRequestCode]).Order(),
            DisputeSubjects.All.SelectMany(entry => entry.Kinds).Order());
        Assert.All(DisputeSubjects.All, entry => Assert.All(entry.Kinds, kind => Assert.Equal(entry.Subject, MessageTexts.Subject(kind))));
        Assert.Equal(
            [MessageKind.RecoveryRequestedWithStopLink, MessageKind.RecoveryRequestedCancelOnly],
            DisputeSubjects.KindsOf("Récupération demandée"));
    }

    [Fact]
    public async Task BP002_AC_60_TheEntryIsPassedToTheStoreWithTheDateAsTheNoticeShowsIt()
    {
        var store = new RecordingStore(Guid.CreateVersion7());
        var operatorAccount = Guid.CreateVersion7();

        var answer = await Handler(store).RecordAsync(Entry(), operatorAccount, TestContext.Current.CancellationToken);

        Assert.Equal(new RecordDisputeAnswer.Recorded(store.Answer!.Value), answer);
        var (entry, recordedBy, recordedAt) = Assert.Single(store.Calls);
        Assert.Equal("awa@example.ci", entry.Contact.Value);
        Assert.Equal([MessageKind.ContactAdded], entry.Kinds);
        Assert.Equal("20/12/2026 à 14:05 GMT", entry.Date);
        Assert.Equal("Je n'ai pas ajouté ce numéro.", entry.Reported);
        Assert.Equal(DisputePath.RemoveContact, entry.Path);
        Assert.Equal(operatorAccount, recordedBy);
        Assert.Equal(At, recordedAt);
    }

    [Fact]
    public async Task ADR_ARCH_081_NoMatchingNoticeIsAnsweredAsSuch()
    {
        var answer = await Handler(new RecordingStore(null)).RecordAsync(Entry(), Guid.CreateVersion7(), TestContext.Current.CancellationToken);

        Assert.IsType<RecordDisputeAnswer.NoNoticeMatches>(answer);
        Assert.Equal("Aucun avis ne correspond à ce contact, cet objet et cette date. Rien n'a été enregistré.", ConsolePageTexts.Of(answer));
    }

    public static TheoryData<string, string> Unusable => new()
    {
        { "contact", nameof(RecordDisputeAnswer.ContactNotUsable) },
        { "subject", nameof(RecordDisputeAnswer.SubjectNotUsable) },
        { "date", nameof(RecordDisputeAnswer.DateNotUsable) },
        { "first instant", nameof(RecordDisputeAnswer.DateNotUsable) },
        { "reported", nameof(RecordDisputeAnswer.ReportedNotUsable) },
        { "path", nameof(RecordDisputeAnswer.PathNotUsable) },
    };

    [Theory]
    [MemberData(nameof(Unusable))]
    public async Task AFieldThatCannotBeUsedIsRefusedAndNothingIsRecorded(string field, string refusal)
    {
        var store = new RecordingStore(Guid.CreateVersion7());
        var entry = field switch
        {
            "contact" => Entry() with { Contact = "pas un contact" },
            "subject" => Entry() with { Subject = "Votre code" },
            "date" => Entry() with { Date = "20/12/2026 14:05" },
            "first instant" => Entry() with { Date = "0001-01-01T00:00" },
            "reported" => Entry() with { Reported = new string('a', DisputeEntry.MaxReportedLength + 1) },
            _ => Entry() with { Path = "speed_up_recovery" },
        };

        var answer = await Handler(store).RecordAsync(entry, Guid.CreateVersion7(), TestContext.Current.CancellationToken);

        Assert.Equal(refusal, answer.GetType().Name);
        Assert.Empty(store.Calls);
    }

    private static DisputeEntryText Entry() =>
        new("awa@example.ci", "Contact ajouté", "2026-12-20T14:05", "  Je n'ai pas ajouté ce numéro. ", "remove_contact");

    private static RecordDisputeHandler Handler(IDisputeStore store) =>
        new(new ContactReader(DestinationList.Create(["+225"]).Value, email => email.ToLowerInvariant()), store, new FakeTimeProvider(At), NullLogger<RecordDisputeHandler>.Instance);

    private sealed class RecordingStore(Guid? answer) : IDisputeStore
    {
        public Guid? Answer => answer;

        public List<(DisputeEntry Entry, Guid Operator, DateTimeOffset At)> Calls { get; } = [];

        public Task<Guid?> RecordAsync(DisputeEntry entry, Guid operatorAccount, DateTimeOffset recordedAt, CancellationToken cancellationToken)
        {
            Calls.Add((entry, operatorAccount, recordedAt));
            return Task.FromResult(answer);
        }

        public Task<DisputeView?> ReadAsync(Guid dispute, CancellationToken cancellationToken) => Task.FromResult<DisputeView?>(null);
    }
}
