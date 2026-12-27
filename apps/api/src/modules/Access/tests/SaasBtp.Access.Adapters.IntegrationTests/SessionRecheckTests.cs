using System.Net;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

        // A sequence, which a rollback does not undo, counts the re-checks, in a schema the API's role may use.
        var schema = $"test_{Guid.NewGuid():N}";
        var rechecks = $"{schema}.rechecks";
        await database.AsSuperuserAsync(
            $"create schema {schema}; grant usage on schema {schema} to saasbtp_api; create sequence {rechecks}; grant usage on sequence {rechecks} to saasbtp_api;");
        await using var api = await FoundingApi.StartAsync(
            database.Api, recheck: $"select nextval('{rechecks}') = 1 and @session is not null");

        AssertEnded(api, await api.FoundAsync(person, reference, "Kouassi BTP", "Siège"));

        Assert.Equal(2L, await database.CountAsSuperuserAsync($"select last_value from {rechecks}"));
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
        var queries = scope.ServiceProvider.GetRequiredService<IAccessQueries>();

        foreach (var unitOfWork in new Func<Task>[]
                 {
                     () => store.FoundAsync(request.Reference, request.OrganizationName, request.WorkspaceName, request.Founder, Token),
                     () => store.FindOwnedAsync(request.Reference, request.Founder, Token),
                     () => queries.ListEnterableWorkspacesAsync(Token),
                     () => queries.FindVisibleOrganizationAsync(new OrganizationId(Guid.CreateVersion7()), Token),
                 })
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(unitOfWork);
            Assert.Contains("SessionRecheckOptions.CheckSql", failure.Message, StringComparison.Ordinal);
        }

        Assert.Empty(commands.Executed);
    }

    private static void AssertEnded(FoundingApi api, Answer answer)
    {
        var entry = Assert.Single(api.Logs.Entries);
        Assert.Contains("answered 401: session ended", entry, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.Unauthorized, "Bearer", null, ""), (answer.Status, answer.Challenge, answer.ContentType, answer.Body));
        Assert.DoesNotContain("Exception", entry, StringComparison.Ordinal);
    }
}
