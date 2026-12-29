using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Access.Adapters.Persistence;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// The Integration proofs of BP001-AC-25 (contract.md §7) for the operation that gives an account the reference to found
/// with: each branch of contract.md §2, and the calls that meet on one rank or one reference (contract.md §4), answered
/// by the module's endpoint as <c>saasbtp_api</c>.
/// </summary>
public sealed class FoundingReferenceTests(AccessDatabase database)
{
    private const string InUse =
        """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.10","title":"The reference is in use.","status":409}""";

    private const string NotTheirs =
        """{"type":"https://tools.ietf.org/html/rfc4918#section-11.2","title":"One or more validation errors occurred.","status":422,"errors":{"follows":["The reference to follow must be one of yours."]}}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BP001_AC_25_AnAccountWithoutAReferenceGetsTheProposedOneAtRank1()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var person = Guid.NewGuid();
        var proposed = Guid.CreateVersion7();

        AssertGives(await api.ReferenceAsync(person, proposed), proposed, organization: null);

        Assert.Equal([proposed], await RanksOfAsync(person));
        Assert.Equal(1L, await database.CountAsSuperuserAsync(
            """
            select count(*) from access.founding_references
            where id = @id and user_id = @person and rank = 1 and aggregate_version = 1
              and created_by = @person::text and created_at is not null and updated_at is null and updated_by is null
            """,
            ("id", proposed), ("person", person)));
    }

    [Fact]
    public async Task BP001_AC_25_TheReferenceStaysTheSameUntilACompanyComesOfIt()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var person = Guid.NewGuid();
        var reference = Guid.CreateVersion7();

        AssertGives(await api.ReferenceAsync(person, reference), reference, organization: null);
        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7()), reference, organization: null);
        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7(), follows: reference), reference, organization: null);

        Assert.Equal([reference], await RanksOfAsync(person));
    }

    [Fact]
    public async Task BP001_AC_25_WithoutFollowsAFoundedReferenceIsAnsweredWithItsCompany()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, reference) = await FoundedAsync(api);

        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7()), reference, organization: reference);

        Assert.Equal([reference], await RanksOfAsync(person));
    }

    [Fact]
    public async Task BP001_AC_25_AfterACompanyTheProposedReferenceIsRecordedAtTheNextRank()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, first) = await FoundedAsync(api);
        var second = Guid.CreateVersion7();

        AssertGives(await api.ReferenceAsync(person, second, follows: first), second, organization: null, first);
        // The rank after it exists now: it is answered, and nothing more is recorded.
        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7(), follows: first), second, organization: null, first);

        Assert.Equal([first, second], await RanksOfAsync(person));
    }

    /// <summary>The highest reference is unused, and two companies came of the earlier ones: both are shown, the latest first.</summary>
    [Fact]
    public async Task BP001_AC_25_EveryEarlierCompanyIsAnsweredTheLatestRankFirst()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, first) = await FoundedAsync(api);
        var second = Guid.CreateVersion7();
        await api.ReferenceAsync(person, second, follows: first);
        await FoundAsync(api, person, second);
        var third = Guid.CreateVersion7();
        await api.ReferenceAsync(person, third, follows: second);

        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7()), third, organization: null, second, first);
        // The rank after the first is not the highest: its own company, and only the ranks before it.
        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7(), follows: first), second, organization: second, first);

        Assert.Equal([first, second, third], await RanksOfAsync(person));
    }

    /// <summary>Another person founded under the account's reference: nothing of it is told, and it does not count as founded.</summary>
    [Fact]
    public async Task BP001_AC_25_ACompanyTheCallerDoesNotOwnIsNeverAnswered()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var person = Guid.NewGuid();
        var reference = Guid.CreateVersion7();
        await api.ReferenceAsync(person, reference);
        await FoundAsync(api, Guid.NewGuid(), reference);

        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7()), reference, organization: null);
        AssertGives(await api.ReferenceAsync(person, Guid.CreateVersion7(), follows: reference), reference, organization: null);

        Assert.Equal([reference], await RanksOfAsync(person));
    }

    /// <summary>The same answer for a reference of another account, founded or not, and for one that exists nowhere.</summary>
    [Fact]
    public async Task BP001_AC_25_AReferenceToFollowThatIsNotTheCallersIsAnswered422AndNothingIsWritten()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (_, founded) = await FoundedAsync(api);
        var outstanding = Guid.CreateVersion7();
        await api.ReferenceAsync(Guid.NewGuid(), outstanding);
        var person = Guid.NewGuid();

        foreach (var follows in new[] { founded, outstanding, Guid.CreateVersion7(), Guid.NewGuid() })
        {
            var refused = await api.ReferenceAsync(person, Guid.CreateVersion7(), follows);

            Assert.Equal((HttpStatusCode.UnprocessableEntity, NotTheirs), (refused.Status, refused.Body));
        }

        Assert.Empty(await RanksOfAsync(person));
    }

    /// <summary>A refused proposal does not hide the other fault: the 422 names each field at fault, and nothing is written.</summary>
    [Fact]
    public async Task BP001_AC_25_ARefusedProposalNamesTheReferenceToFollowTooUnlessItIsTheCallers()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, own, theirs) = (Guid.NewGuid(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await api.ReferenceAsync(person, own);
        await api.ReferenceAsync(Guid.NewGuid(), theirs);
        const string proposal = "\"proposedId\":[\"The proposed reference must be a UUIDv7.\"]";

        foreach (var follows in new[] { theirs, Guid.CreateVersion7(), Guid.NewGuid() })
        {
            var refused = await api.ReferenceAsync(person, Guid.NewGuid(), follows);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
            Assert.Equal(NotTheirs.Replace("\"follows\"", $"{proposal},\"follows\"", StringComparison.Ordinal), refused.Body);
        }

        var proposalOnly = await api.ReferenceAsync(person, Guid.NewGuid(), own);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, proposalOnly.Status);
        Assert.EndsWith($"\"errors\":{{{proposal}}}}}", proposalOnly.Body, StringComparison.Ordinal);

        Assert.Equal([own], await RanksOfAsync(person));
    }

    /// <summary>The first opening is held at its commit; the second waits on the key of the account's first rank.</summary>
    [Fact]
    public async Task BP001_AC_25_OpeningsAtTheSameMomentGiveOneUnusedReference()
    {
        var gate = new CommitGate();
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(gate));
        var person = Guid.NewGuid();
        var proposed = Guid.CreateVersion7();

        var answers = await RaceAsync(
            gate, () => api.ReferenceAsync(person, proposed), () => api.ReferenceAsync(person, Guid.CreateVersion7()));

        Assert.All(answers, answer => AssertGives(answer, proposed, organization: null));
        Assert.Equal(7, answers[1].Reference.Id.Version);
        Assert.Equal([proposed], await RanksOfAsync(person));
    }

    [Fact]
    public async Task BP001_AC_25_TwoCallsForOneNextRankGiveOneRowAndOneAnswer()
    {
        Guid person;
        Guid first;
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            (person, first) = await FoundedAsync(before);
        }

        var gate = new CommitGate();
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(gate));
        var second = Guid.CreateVersion7();

        var answers = await RaceAsync(
            gate, () => api.ReferenceAsync(person, second, first), () => api.ReferenceAsync(person, Guid.CreateVersion7(), first));

        Assert.All(answers, answer => AssertGives(answer, second, organization: null, first));
        Assert.Equal([first, second], await RanksOfAsync(person));
    }

    /// <summary>
    /// One request sent twice at once meets the primary key first, though the proposal is the caller's own reference by then.
    /// </summary>
    [Fact]
    public async Task BP001_AC_25_OneProposalSentTwiceAtOnceByOneAccountIsAnsweredTwice()
    {
        var gate = new CommitGate();
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(gate));
        var person = Guid.NewGuid();
        var proposed = Guid.CreateVersion7();

        var answers = await RaceAsync(gate, () => api.ReferenceAsync(person, proposed), () => api.ReferenceAsync(person, proposed));

        Assert.All(answers, answer => AssertGives(answer, proposed, organization: null));
        Assert.Equal([proposed], await RanksOfAsync(person));
    }

    [Fact]
    public async Task BP001_AC_25_OneReferenceProposedByTwoAccountsIsRecordedOnceTheOtherAnswered409()
    {
        var gate = new CommitGate();
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(gate));
        var one = Guid.NewGuid();
        var other = Guid.NewGuid();
        var proposed = Guid.CreateVersion7();

        var answers = await RaceAsync(gate, () => api.ReferenceAsync(one, proposed), () => api.ReferenceAsync(other, proposed));

        AssertGives(answers[0], proposed, organization: null);
        Assert.Equal((HttpStatusCode.Conflict, "application/problem+json", InUse), (answers[1].Status, answers[1].ContentType, answers[1].Body));
        Assert.Equal([proposed], await RanksOfAsync(one));
        Assert.Empty(await RanksOfAsync(other));
        Assert.Single(api.Logs.Entries, entry => entry.Contains("answered 409: identifier in use", StringComparison.Ordinal));

        // The next call carries a new proposal.
        var own = Guid.CreateVersion7();
        AssertGives(await api.ReferenceAsync(other, own), own, organization: null);
    }

    [Fact]
    public async Task BP001_AC_25_AnEarlierReferenceOfTheCallerProposedAgainIsAnswered409()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, first) = await FoundedAsync(api);

        var refused = await api.ReferenceAsync(person, first, follows: first);

        Assert.Equal((HttpStatusCode.Conflict, InUse), (refused.Status, refused.Body));
        Assert.Equal([first], await RanksOfAsync(person));
    }

    /// <summary>
    /// Before the losing opening inserts, another page records rank 1, founds under it, and records rank 2: the losing one
    /// answers the reference recorded at the rank it lost, not the highest (contract.md §4).
    /// </summary>
    [Fact]
    public async Task BP001_AC_25_AnOpeningThatLostItsRankAnswersThatRankEvenOnceTheAccountMovedOn()
    {
        var founding = Founding.New();
        var next = Guid.CreateVersion7();
        var other = new BeforeTheFirstReferenceInsert(async () =>
        {
            await using var session = await database.AsAsync(founding.UserId);
            await session.InsertFoundingReferenceAsync(founding.OrganizationId, founding.UserId, 1);
            await founding.InsertAsync(session);
            await session.InsertFoundingReferenceAsync(next, founding.UserId, 2);
            await session.CommitAsync();
        });
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(other));

        var answer = await api.ReferenceAsync(founding.UserId, Guid.CreateVersion7());

        AssertGives(answer, founding.OrganizationId, organization: founding.OrganizationId);
        Assert.Equal(1, other.Inserts);
        Assert.Equal([founding.OrganizationId, next], await RanksOfAsync(founding.UserId));
    }

    [Fact]
    public async Task BP001_AC_25_AnyOtherFailureIsAnswered500WithNoDetailAndRecordsNothing()
    {
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(new FailingCommit()));
        var person = Guid.NewGuid();

        var failed = await api.ReferenceAsync(person, Guid.CreateVersion7());

        Assert.Equal((HttpStatusCode.InternalServerError, ""), (failed.Status, failed.Body));
        Assert.Empty(await RanksOfAsync(person));
        var logged = Assert.Single(api.Logs.Entries, entry => entry.Contains("answered 500:", StringComparison.Ordinal));
        Assert.Contains(nameof(ForcedFailureException), logged, StringComparison.Ordinal);
        Assert.DoesNotContain("A failure forced", logged, StringComparison.Ordinal);
        Assert.DoesNotContain(person.ToString(), logged, StringComparison.OrdinalIgnoreCase);
    }

    private static Action<IServiceCollection> Intercepted(IInterceptor interceptor) =>
        services => services.ConfigureDbContext<AccessDbContext>(options => options.AddInterceptors(interceptor));

    private static void AssertGives(Answer answer, Guid id, Guid? organization, params Guid[] previous)
    {
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var given = answer.Reference;
        Assert.Equal((id, organization), (given.Id, given.Organization));
        Assert.Equal(previous, given.Previous);
    }

    /// <summary>A new person asks for a reference and founds a company under it.</summary>
    private static async Task<(Guid Person, Guid Reference)> FoundedAsync(FoundingApi api)
    {
        var person = Guid.NewGuid();
        var reference = Guid.CreateVersion7();
        AssertGives(await api.ReferenceAsync(person, reference), reference, organization: null);
        await FoundAsync(api, person, reference);
        return (person, reference);
    }

    private static async Task FoundAsync(FoundingApi api, Guid person, Guid reference) =>
        Assert.Equal(HttpStatusCode.Created, (await api.FoundAsync(person, reference, "Kouassi BTP", "Siège")).Status);

    /// <summary>Holds the first call at its commit, and lets it go once the second waits on a key it holds.</summary>
    private async Task<Answer[]> RaceAsync(CommitGate gate, Func<Task<Answer>> first, Func<Task<Answer>> second)
    {
        var held = first();
        var holder = await gate.Held.WaitAsync(TimeSpan.FromSeconds(30), Token);
        var waiting = second();
        await CommitGate.WaitUntilBlockedByAsync(database, holder);
        gate.Release();
        return await Task.WhenAll(held, waiting);
    }

    /// <summary>The person's references by rank, the first being rank 1, read past row level security.</summary>
    private async Task<IReadOnlyList<Guid>> RanksOfAsync(Guid person)
    {
        Assert.Equal(0L, await database.CountAsSuperuserAsync(
            "select count(*) from (select rank, row_number() over (order by rank) as n from access.founding_references where user_id = @person) r where rank <> n",
            ("person", person)));
        return await database.IdentifiersAsSuperuserAsync(
            "select id from access.founding_references where user_id = @person order by rank", ("person", person));
    }
}
