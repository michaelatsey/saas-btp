using System.Net;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Access.Adapters.Persistence;
using SaasBtp.Access.Adapters.Persistence.Founding;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// The re-check of the session by every unit of work of the module (ADR-ARCH-054 decision 4): a session found
/// ended is answered 401 with a bare challenge by each operation, and no statement of the module runs; without
/// the re-check a host gives, no unit of work runs at all.
/// </summary>
public sealed class SessionRecheckTests(AccessDatabase database) : IClassFixture<AccessDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_054_Decision4_AFoundingWhoseSessionEndedIsAnswered401AndNothingIsWritten()
    {
        await using var api = await FoundingApi.StartAsync(database.Api, recheck: TestSession.Ended);
        var (person, reference) = (Guid.NewGuid(), Guid.CreateVersion7());

        AssertEnded(api, await api.FoundAsync(person, reference, "Kouassi BTP", "Siège"));

        Assert.Equal(0L, await database.CountAsSuperuserAsync("select count(*) from access.organizations where id = @id", ("id", reference)));
        Assert.Equal(0L, await database.CountAsSuperuserAsync("select count(*) from access.profiles where user_id = @id", ("id", person)));
    }

    /// <summary>
    /// A replay runs two units of work: here the session ends between them, so the first one meets the
    /// reference in use and the second one, which reads the organization, is refused.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision4_AReplayWhoseSessionEndsBetweenItsUnitsOfWorkIsAnswered401()
    {
        var (person, reference) = (Guid.NewGuid(), Guid.CreateVersion7());
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            Assert.Equal(HttpStatusCode.Created, (await before.FoundAsync(person, reference, "Kouassi BTP", "Siège")).Status);
        }

        var rechecks = await CountedRechecksAsync();
        await using var api = await FoundingApi.StartAsync(
            database.Api, recheck: $"select nextval('{rechecks}') = 1 and @session is not null");

        AssertEnded(api, await api.FoundAsync(person, reference, "Kouassi BTP", "Siège"));

        Assert.Equal(2L, await database.CountAsSuperuserAsync($"select last_value from {rechecks}"));
    }

    [Fact]
    public async Task ADR_ARCH_054_Decision4_AReferenceAskedForOnceTheSessionEndedIsAnswered401AndNothingIsRecorded()
    {
        await using var api = await FoundingApi.StartAsync(database.Api, recheck: TestSession.Ended);
        var person = Guid.NewGuid();

        AssertEnded(api, await api.ReferenceAsync(person, Guid.CreateVersion7()));

        Assert.Equal(0L, await database.CountAsSuperuserAsync("select count(*) from access.founding_references where user_id = @id", ("id", person)));
    }

    /// <summary>
    /// An opening that lost its rank runs a second unit of work, which reads the reference recorded first: here the session
    /// ends between the two, and the second one is refused.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision4_AnOpeningThatLostItsRankAndWhoseSessionEndedMeanwhileIsAnswered401()
    {
        var (person, reference) = (Guid.NewGuid(), Guid.CreateVersion7());
        var rechecks = await CountedRechecksAsync();
        var other = new BeforeTheFirstReferenceInsert(async () =>
        {
            await using var session = await database.AsAsync(person);
            await session.InsertFoundingReferenceAsync(reference, person, 1);
            await session.CommitAsync();
        });
        await using var api = await FoundingApi.StartAsync(
            database.Api,
            services => services.ConfigureDbContext<AccessDbContext>(options => options.AddInterceptors(other)),
            recheck: $"select nextval('{rechecks}') = 1 and @session is not null");

        AssertEnded(api, await api.ReferenceAsync(person, Guid.CreateVersion7()));

        Assert.Equal(1, other.Inserts);
        Assert.Equal(2L, await database.CountAsSuperuserAsync($"select last_value from {rechecks}"));
        Assert.Equal([reference], await database.IdentifiersAsSuperuserAsync(
            "select id from access.founding_references where user_id = @id", ("id", person)));
    }

    /// <summary>A 409 with <c>replacementId</c> records the next reference in a second unit of work: here the session ends before it.</summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision4_A409WhoseSessionEndsBeforeTheNextReferenceIsRecordedIsAnswered401()
    {
        var (person, reference) = (Guid.NewGuid(), Guid.CreateVersion7());
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            Assert.Equal(HttpStatusCode.OK, (await before.ReferenceAsync(person, reference)).Status);
            Assert.Equal(HttpStatusCode.Created, (await before.FoundAsync(Guid.NewGuid(), reference, "Kouassi BTP", "Siège")).Status);
        }

        var rechecks = await CountedRechecksAsync();
        await using var api = await FoundingApi.StartAsync(
            database.Api, recheck: $"select nextval('{rechecks}') = 1 and @session is not null");

        AssertEnded(api, await api.FoundAsync(person, reference, "Kouassi BTP", "Siège", Guid.CreateVersion7()));

        Assert.Equal(2L, await database.CountAsSuperuserAsync($"select last_value from {rechecks}"));
        Assert.Equal([reference], await database.IdentifiersAsSuperuserAsync(
            "select id from access.founding_references where user_id = @id", ("id", person)));
    }

    [Theory]
    [InlineData("workspaces")]
    [InlineData("organization")]
    public async Task ADR_ARCH_054_Decision4_AReadWhoseSessionEndedIsAnswered401(string read)
    {
        var (person, reference) = (Guid.NewGuid(), Guid.CreateVersion7());
        var path = read == "workspaces" ? "/api/v1/workspaces" : $"{FoundingApi.Path}/{reference:D}";
        await using (var before = await FoundingApi.StartAsync(database.Api))
        {
            Assert.Equal(HttpStatusCode.Created, (await before.FoundAsync(person, reference, "Kouassi BTP", "Siège")).Status);
            Assert.Equal(HttpStatusCode.OK, (await before.GetAsync(person, path)).Status);
        }

        await using var api = await FoundingApi.StartAsync(database.Api, recheck: TestSession.Ended);

        AssertEnded(api, await api.GetAsync(person, path));
    }

    /// <summary>
    /// A host that gives a session but no re-check: every unit of work fails, as a fault of the host and never
    /// as an ended session, and no statement of the module runs.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision4_WithoutAHostsRecheckNoUnitOfWorkRuns()
    {
        var commands = new CommandLog();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(commands));
        services.AddSingleton<IUnitOfWorkSubject>(new TestSubject { Current = Guid.NewGuid() });
        services.AddSession(checkSql: null);
        services.AddAccessModule(ModuleServices.Configuration(database.Api));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var request = FoundingRequest.New();
        var store = scope.ServiceProvider.GetRequiredService<FoundingStore>();
        var references = scope.ServiceProvider.GetRequiredService<IFoundingReferenceStore>();
        var queries = scope.ServiceProvider.GetRequiredService<IAccessQueries>();

        foreach (var unitOfWork in new Func<Task>[]
                 {
                     () => store.FoundAsync(request.Reference, request.OrganizationName, request.WorkspaceName, request.Founder, Token),
                     () => store.FindOwnedAsync(request.Reference, request.Founder, Token),
                     () => store.FoundUnderTheirsAsync(request.Reference, request.OrganizationName, request.WorkspaceName, request.Founder, Token),
                     () => store.FindOwnedOrGiveNextAsync(request.Reference, new OrganizationId(Guid.CreateVersion7()), request.Founder, Token),
                     () => references.GiveAsync(request.Reference, follows: null, request.Founder, Token),
                     () => references.IsTheirsAsync(request.Reference, request.Founder, Token),
                     () => queries.ListEnterableWorkspacesAsync(Token),
                     () => queries.FindVisibleOrganizationAsync(new OrganizationId(Guid.CreateVersion7()), Token),
                 })
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(unitOfWork);
            Assert.Contains("SessionRecheckOptions.CheckSql", failure.Message, StringComparison.Ordinal);
        }

        Assert.Empty(commands.Executed);
    }

    /// <summary>A sequence, which a rollback does not undo, to count the re-checks, in a schema the API's role may use.</summary>
    private async Task<string> CountedRechecksAsync()
    {
        var schema = $"test_{Guid.NewGuid():N}";
        var rechecks = $"{schema}.rechecks";
        await database.AsSuperuserAsync(
            $"create schema {schema}; grant usage on schema {schema} to saasbtp_api; create sequence {rechecks}; grant usage on sequence {rechecks} to saasbtp_api;");
        return rechecks;
    }

    private static void AssertEnded(FoundingApi api, Answer answer)
    {
        var entry = Assert.Single(api.Logs.Entries);
        Assert.Contains("answered 401: session ended", entry, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.Unauthorized, "Bearer", null, ""), (answer.Status, answer.Challenge, answer.ContentType, answer.Body));
        Assert.DoesNotContain("Exception", entry, StringComparison.Ordinal);
    }
}
