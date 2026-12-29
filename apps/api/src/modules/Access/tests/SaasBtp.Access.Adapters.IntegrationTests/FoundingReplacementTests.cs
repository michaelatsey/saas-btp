using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Access.Adapters.Persistence;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// The Integration proofs of BP001-AC-21, 24 and 25 (contract.md §7) that need both a founding and the founding references:
/// a founding sent with <c>replacementId</c>, as the web application's server sends it, answered by the module's endpoint as
/// <c>saasbtp_api</c> (contract.md §2 and §3). Without it, <see cref="FoundingReplayTests"/> has the other cases.
/// </summary>
public sealed class FoundingReplacementTests(AccessDatabase database)
{
    private const string InUse =
        """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.10","title":"The reference is in use.","status":409}""";

    private const string NotTheirs =
        """{"type":"https://tools.ietf.org/html/rfc4918#section-11.2","title":"One or more validation errors occurred.","status":422,"errors":{"organizationId":["The reference must be a UUIDv7."]}}""";

    private const string Company = "Kouassi BTP";

    private const string Site = "Siège";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_21_AReferenceOfTheCallerWithNothingUnderItFounds(bool withReplacement)
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var person = Guid.NewGuid();
        var reference = await GivenAsync(api, person);

        var founded = await api.FoundAsync(person, reference, Company, Site, Replacement(withReplacement));

        Assert.Equal(HttpStatusCode.Created, founded.Status);
        Assert.Equal((reference, Company, "declared"), founded.Organization);
        Assert.Equal([reference], await RanksOfAsync(person));
    }

    /// <summary>The replay, for a company founded under a reference of the caller and for one that is not, as a founding from elsewhere.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BP001_AC_21_AnOrganizationTheCallerOwnsIsReplayedWhetherItsReferenceIsTheirsOrNot(bool given, bool withReplacement)
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var person = Guid.NewGuid();
        var reference = given ? await GivenAsync(api, person) : Guid.CreateVersion7();
        await FoundAsync(api, person, reference);

        var replayed = await api.FoundAsync(person, reference, "Kouassi Bâtiment", "Dépôt", Replacement(withReplacement));

        Assert.Equal(HttpStatusCode.OK, replayed.Status);
        Assert.Equal((reference, Company, "declared"), replayed.Organization);
        Assert.Equal(given ? [reference] : [], await RanksOfAsync(person));
        await AssertFoundedOnceAsync(reference);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_21_AReferenceOfTheCallerUsedByAnotherPersonIsAnswered409(bool withReplacement)
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, reference) = await UsedByAnotherAsync(api);
        var replacement = Replacement(withReplacement);

        var refused = await api.FoundAsync(person, reference, "Autre Société", "Autre Site", replacement);

        AssertInUse(refused);
        Assert.Equal(replacement is { } next ? [reference, next] : [reference], await RanksOfAsync(person));
        Assert.Equal(0L, await CountAsync("select count(*) from access.profiles where user_id = @id", person));
        await AssertFoundedOnceAsync(reference);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_21_AnotherPersonsOrganizationUnderNoReferenceOfTheCallerIsRefusedBeforeItIsCompared(bool withReplacement)
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var reference = Guid.CreateVersion7();
        await FoundAsync(api, Guid.NewGuid(), reference);
        var person = Guid.NewGuid();

        var refused = await api.FoundAsync(person, reference, "Autre Société", "Autre Site", Replacement(withReplacement));

        if (withReplacement)
        {
            AssertNotTheirs(refused);
        }
        else
        {
            AssertInUse(refused);
        }

        Assert.Empty(await RanksOfAsync(person));
        Assert.Equal(0L, await CountAsync("select count(*) from access.profiles where user_id = @id", person));
        await AssertFoundedOnceAsync(reference);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_21_NothingUnderNoReferenceOfTheCallerFoundsOnlyWithoutAReplacement(bool withReplacement)
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, reference) = (Guid.NewGuid(), Guid.CreateVersion7());

        var answer = await api.FoundAsync(person, reference, Company, Site, Replacement(withReplacement));

        if (withReplacement)
        {
            AssertNotTheirs(answer);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Created, answer.Status);
        }

        var founded = withReplacement ? 0L : 1L;
        Assert.Equal(founded, await CountAsync("select count(*) from access.organizations where id = @id", reference));
        Assert.Equal(founded, await CountAsync("select count(*) from access.profiles where user_id = @id", person));
        Assert.Empty(await RanksOfAsync(person));
    }

    /// <summary>
    /// The 422 tells nothing of what the reference identifies (INV-ACCESS-09): one answer and one log line for each case, and no
    /// insert sent. The membership and the ownership that is not the current one cannot come of the API: they are inserted as
    /// the container's superuser.
    /// </summary>
    [Fact]
    public async Task BP001_AC_21_TheRefusalIsTheSameWhateverExistsUnderTheReferenceAndNothingIsWritten()
    {
        var (person, profile) = (Guid.NewGuid(), Guid.CreateVersion7());
        var (nothing, theirReference) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (theirs, member, formerOwner) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            await before.ReferenceAsync(Guid.NewGuid(), theirReference);
            foreach (var organization in new[] { theirs, member, formerOwner })
            {
                await FoundAsync(before, Guid.NewGuid(), organization);
            }
        }

        await using (var setup = await Session.BeginAsync(database.Superuser, subject: null))
        {
            await setup.InsertProfileAsync(profile, person, returning: false);
            await setup.InsertMembershipAsync(Guid.CreateVersion7(), profile, member, returning: false);
            await setup.InsertOwnershipAsync(Guid.CreateVersion7(), profile, formerOwner, returning: false);
            await setup.CommitAsync();
        }

        var commands = new CommandLog();
        await using var api = await FoundingApi.StartAsync(
            database.Api, services => services.AddLogging(logging => logging.AddProvider(commands)));

        foreach (var reference in new[] { nothing, theirReference, theirs, member, formerOwner })
        {
            AssertNotTheirs(await api.FoundAsync(person, reference, Company, Site, Guid.CreateVersion7()));
        }

        Assert.Equal(5, api.Logs.Entries.Count);
        Assert.Contains("answered 422: organizationId", Assert.Single(api.Logs.Entries.Distinct()), StringComparison.Ordinal);
        Assert.NotEmpty(commands.Executed);
        Assert.Empty(commands.Inserts);
        Assert.Empty(await RanksOfAsync(person));
    }

    [Fact]
    public async Task BP001_AC_25_TwoLate409ForOneReferenceGiveTheSameNextOneEvenOnceItWasFounded()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, reference) = await UsedByAnotherAsync(api);
        var next = Guid.CreateVersion7();

        AssertInUse(await api.FoundAsync(person, reference, Company, Site, next));
        Assert.Equal((next, null), await FollowingAsync(api, person, reference));

        var founded = await api.FoundAsync(person, next, Company, Site, Guid.CreateVersion7());
        Assert.Equal(HttpStatusCode.Created, founded.Status);

        AssertInUse(await api.FoundAsync(person, reference, "Kouassi Bâtiment", "Dépôt", Guid.CreateVersion7()));
        Assert.Equal((next, next), await FollowingAsync(api, person, reference));

        Assert.Equal([reference, next], await RanksOfAsync(person));
        await AssertFoundedOnceAsync(next);
    }

    /// <summary>
    /// The first 409 is held at the commit of its recording: it is not answered before that commit, and the second waits on the
    /// key of the rank.
    /// </summary>
    [Fact]
    public async Task BP001_AC_25_The409IsAnsweredOnceTheNextReferenceIsCommittedAndTwoAtOnceRecordOne()
    {
        Guid person;
        Guid reference;
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            (person, reference) = await UsedByAnotherAsync(before);
        }

        var gate = new CommitGate();
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(gate));
        var next = Guid.CreateVersion7();

        var first = api.FoundAsync(person, reference, Company, Site, next);
        var holder = await gate.Held.WaitAsync(TimeSpan.FromSeconds(30), Token);
        var second = api.FoundAsync(person, reference, Company, Site, Guid.CreateVersion7());
        await CommitGate.WaitUntilBlockedByAsync(database, holder);
        Assert.False(first.IsCompleted, "The 409 was answered before the next reference was committed.");
        Assert.Equal([reference], await RanksOfAsync(person));
        gate.Release();

        Assert.All(await Task.WhenAll(first, second), AssertInUse);
        Assert.Equal([reference, next], await RanksOfAsync(person));
        Assert.Equal((next, null), await FollowingAsync(api, person, reference));
    }

    /// <summary>The replacement is another account's reference, or an earlier one of the caller: the next sending carries a new one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_25_AReplacementAlreadyUsedRecordsNothingAndTheAnswerStays409(bool callersOwn)
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, first) = (Guid.NewGuid(), Guid.CreateVersion7());
        await api.ReferenceAsync(person, first);
        await FoundAsync(api, person, first);
        var second = Guid.CreateVersion7();
        await api.ReferenceAsync(person, second, follows: first);
        await FoundAsync(api, Guid.NewGuid(), second);
        var used = callersOwn ? first : await GivenAsync(api, Guid.NewGuid());

        AssertInUse(await api.FoundAsync(person, second, Company, Site, used));
        Assert.Equal([first, second], await RanksOfAsync(person));

        var next = Guid.CreateVersion7();
        AssertInUse(await api.FoundAsync(person, second, Company, Site, next));
        Assert.Equal([first, second, next], await RanksOfAsync(person));
    }

    /// <summary>The founding's own transaction rolled back on the primary key: the only commit, which fails, is the recording's.</summary>
    [Fact]
    public async Task BP001_AC_25_AFailedRecordingIsAnswered500AndTheSameRequestSentAgainRecordsTheNextReference()
    {
        await using var api = await FoundingApi.StartAsync(database.Api);
        var (person, reference) = await UsedByAnotherAsync(api);
        var next = Guid.CreateVersion7();

        await using (var failing = await FoundingApi.StartAsync(database.Api, Intercepted(new FailingCommit())))
        {
            var failed = await failing.FoundAsync(person, reference, Company, Site, next);

            Assert.Equal((HttpStatusCode.InternalServerError, ""), (failed.Status, failed.Body));
            Assert.Contains(nameof(ForcedFailureException), Assert.Single(failing.Logs.Entries), StringComparison.Ordinal);
        }

        Assert.Equal([reference], await RanksOfAsync(person));

        AssertInUse(await api.FoundAsync(person, reference, Company, Site, next));
        Assert.Equal([reference, next], await RanksOfAsync(person));
    }

    /// <summary>
    /// The founding is held at its commit while the founder reads that no company exists and gives up: the reference is still
    /// theirs, so a founding asked then, with another name, waits for the first one and is answered its company.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_24_AFoundingCommittedAfterItWasReadAsAbsentIsTheFoundersAndTheOnlyOne(bool hasProfile)
    {
        var person = Guid.NewGuid();
        Guid reference;
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            reference = await GivenAsync(before, person);
            if (hasProfile)
            {
                await FoundAsync(before, person, reference);
                var next = Guid.CreateVersion7();
                await before.ReferenceAsync(person, next, follows: reference);
                reference = next;
            }
        }

        var gate = new CommitGate();
        await using var api = await FoundingApi.StartAsync(database.Api, Intercepted(gate));
        var path = $"{FoundingApi.Path}/{reference:D}";

        var late = api.FoundAsync(person, reference, Company, Site, Guid.CreateVersion7());
        var holder = await gate.Held.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(person, path)).Status);
        var outstanding = (await api.ReferenceAsync(person, Guid.CreateVersion7())).Reference;
        Assert.Equal((reference, null), (outstanding.Id, outstanding.Organization));

        var asked = api.FoundAsync(person, reference, "Kouassi Bâtiment", "Dépôt", Guid.CreateVersion7());
        await CommitGate.WaitUntilBlockedByAsync(database, holder);
        gate.Release();
        var answers = await Task.WhenAll(late, asked);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.OK], answers.Select(answer => answer.Status));
        Assert.All(answers, answer => Assert.Equal((reference, Company, "declared"), answer.Organization));
        Assert.Equal((reference, Company, "declared"), (await api.GetAsync(person, path)).Organization);
        Assert.Equal(reference, (await api.ReferenceAsync(person, Guid.CreateVersion7())).Reference.Organization);
        await AssertFoundedOnceAsync(reference);
        Assert.Equal(hasProfile ? 2L : 1L, await CountAsync(
            "select count(*) from access.ownerships w join access.profiles p on p.id = w.profile_id where p.user_id = @id", person));
    }

    private static Action<IServiceCollection> Intercepted(IInterceptor interceptor) =>
        services => services.ConfigureDbContext<AccessDbContext>(options => options.AddInterceptors(interceptor));

    private static Guid? Replacement(bool sent) => sent ? Guid.CreateVersion7() : null;

    private static void AssertInUse(Answer answer) =>
        Assert.Equal((HttpStatusCode.Conflict, "application/problem+json", InUse), (answer.Status, answer.ContentType, answer.Body));

    private static void AssertNotTheirs(Answer answer) =>
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "application/problem+json", NotTheirs), (answer.Status, answer.ContentType, answer.Body));

    /// <summary>The person asks for their first reference.</summary>
    private static async Task<Guid> GivenAsync(FoundingApi api, Guid person)
    {
        var reference = Guid.CreateVersion7();
        Assert.Equal(reference, (await api.ReferenceAsync(person, reference)).Reference.Id);
        return reference;
    }

    /// <summary>A new person's reference, under which another person founded without <c>replacementId</c>.</summary>
    private static async Task<(Guid Person, Guid Reference)> UsedByAnotherAsync(FoundingApi api)
    {
        var person = Guid.NewGuid();
        var reference = await GivenAsync(api, person);
        await FoundAsync(api, Guid.NewGuid(), reference);
        return (person, reference);
    }

    private static async Task FoundAsync(FoundingApi api, Guid person, Guid reference) =>
        Assert.Equal(HttpStatusCode.Created, (await api.FoundAsync(person, reference, Company, Site)).Status);

    /// <summary>The reference after <paramref name="reference"/>, as the web application's server reads it after a 409, and its company.</summary>
    private static async Task<(Guid Id, Guid? Organization)> FollowingAsync(FoundingApi api, Guid person, Guid reference)
    {
        var following = (await api.ReferenceAsync(person, Guid.CreateVersion7(), follows: reference)).Reference;
        return (following.Id, following.Organization);
    }

    /// <summary>One company under the reference, with the names of its first founding and never changed, read past row level security.</summary>
    private async Task AssertFoundedOnceAsync(Guid reference)
    {
        Assert.Equal(1L, await CountAsync(
            "select count(*) from access.organizations where id = @id and name = 'Kouassi BTP' and updated_at is null", reference));
        Assert.Equal(1L, await CountAsync(
            "select count(*) from access.workspaces where organization_id = @id and name = 'Siège' and updated_at is null", reference));
        foreach (var table in new[] { "ownerships", "memberships", "workspace_accesses", "workspaces" })
        {
            Assert.Equal(1L, await CountAsync($"select count(*) from access.{table} where organization_id = @id", reference));
        }
    }

    private Task<long> CountAsync(string sql, Guid id) => database.CountAsSuperuserAsync(sql, ("id", id));

    /// <summary>The person's references by rank, read past row level security.</summary>
    private Task<IReadOnlyList<Guid>> RanksOfAsync(Guid person) => database.IdentifiersAsSuperuserAsync(
        "select id from access.founding_references where user_id = @person order by rank", ("person", person));
}
