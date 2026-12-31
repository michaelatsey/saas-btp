using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// What a person may do in each workspace they enter, as the host answers <c>GET /api/v1/workspaces</c> (contract.md BP-006 §2,
/// §7, "Host"; ADR-ARCH-095 section 5), on the production validation path and a database of the class's own. What no process
/// creates yet, an access given to another person or ended, is written as the container's superuser.
/// </summary>
public sealed class ListWorkspacesEndpointTests(FoundingDatabase database) : IClassFixture<FoundingDatabase>, IDisposable
{
    private readonly TestKey _key = new("published");

    private readonly CapturedLogs _logs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BP006_AC_01_INV_ACCESS_12_AFounderIsToldThatTheyMayCreateASite()
    {
        await using var api = Start();
        using var client = api.CreateClient();
        var founder = Guid.NewGuid();
        var before = DateTimeOffset.UtcNow;
        await FoundAsync(client, founder);

        var workspace = Assert.Single(await ListAsync(client, founder));

        Assert.Equal(["createdAt", "id", "name", "organizationId", "permissions"], Names(workspace));
        Assert.Equal(["create_site"], Permissions(workspace));
        var createdAt = workspace.GetProperty("createdAt").GetDateTimeOffset();
        Assert.Equal(TimeSpan.Zero, createdAt.Offset);
        Assert.InRange(createdAt, before.AddMilliseconds(-1), DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task INV_ACCESS_05_AnOwnerWhoseAccessEndedIsToldOfNoWorkspace()
    {
        await using var api = Start();
        using var client = api.CreateClient();
        var founder = Guid.NewGuid();
        var organization = await FoundAsync(client, founder);

        await Sessions.ExecuteAsync(
            database.Superuser,
            "update access.workspace_accesses set ended_at = now() where organization_id = @id",
            ("id", organization));

        Assert.Empty(await ListAsync(client, founder));
    }

    [Fact]
    public async Task INV_ACCESS_14_APersonWithAnAccessAndNoRoleIsToldOfNoPermission()
    {
        await using var api = Start();
        using var client = api.CreateClient();
        var organization = await FoundAsync(client, Guid.NewGuid());
        var member = Guid.NewGuid();
        var own = await FoundAsync(client, member);
        await Sessions.ExecuteAsync(
            database.Superuser,
            """
            insert into access.workspace_accesses (id, profile_id, workspace_id, organization_id, created_at, created_by, aggregate_version)
            select @id, p.id, w.id, w.organization_id, now(), 'integration-test', 1
            from access.workspaces w cross join access.profiles p
            where w.organization_id = @organization and p.user_id = @member
            """,
            ("id", Guid.CreateVersion7()), ("organization", organization), ("member", member));

        var workspaces = (await ListAsync(client, member)).ToDictionary(workspace => workspace.GetProperty("organizationId").GetGuid());

        Assert.Equal(2, workspaces.Count);
        Assert.Empty(Permissions(workspaces[organization]));
        Assert.Equal(["create_site"], Permissions(workspaces[own]));
    }

    /// <summary>
    /// The permissions cannot be read and the workspaces can: these are answered without <c>permissions</c>, never a 500, and
    /// the log names the class of the failure and no value.
    /// </summary>
    [Fact]
    public async Task BP006_AC_01_PermissionsThatCannotBeReadLeaveTheWorkspacesWithoutThem()
    {
        await using var api = Start();
        using var client = api.CreateClient();
        var founder = Guid.NewGuid();
        var organization = await FoundAsync(client, founder);
        _logs.Clear();
        await Sessions.ExecuteAsync(database.Superuser, "revoke execute on function access.may_in_workspace(text, uuid) from saasbtp_api");
        try
        {
            var workspace = Assert.Single(await ListAsync(client, founder));

            Assert.Equal(["createdAt", "id", "name", "organizationId"], Names(workspace));
            Assert.Equal(organization, workspace.GetProperty("organizationId").GetGuid());
        }
        finally
        {
            await Sessions.ExecuteAsync(database.Superuser, "grant execute on function access.may_in_workspace(text, uuid) to saasbtp_api");
        }

        var entry = Assert.Single(_logs.Entries, entry => entry.StartsWith("Workspaces listed without their permissions, answered 200: ", StringComparison.Ordinal));
        Assert.Contains("(SQLSTATE 42501)", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("may_in_workspace", entry, StringComparison.Ordinal);
        Assert.DoesNotContain(founder.ToString("D"), entry, StringComparison.OrdinalIgnoreCase);

        // Read again, they are back.
        Assert.Equal(["create_site"], Permissions(Assert.Single(await ListAsync(client, founder))));
    }

    /// <summary>
    /// The permissions' table is locked, so their read hangs: the workspaces are answered without them, within the 5 s that the
    /// web application waits.
    /// </summary>
    [Fact]
    public async Task BP006_AC_01_PermissionsThatHangLeaveTheWorkspacesWithoutThem()
    {
        await using var api = Start();
        using var client = api.CreateClient();
        var founder = Guid.NewGuid();
        await FoundAsync(client, founder);
        Assert.Equal(["create_site"], Permissions(Assert.Single(await ListAsync(client, founder))));

        await using var holder = new NpgsqlConnection(database.Superuser);
        await holder.OpenAsync(Token);
        await using var transaction = await holder.BeginTransactionAsync(Token);
        await using var hold = new NpgsqlCommand("lock table access.role_permissions in access exclusive mode", holder, transaction);
        await hold.ExecuteNonQueryAsync(Token);

        var workspaces = await ListAsync(client, founder).WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Equal(["createdAt", "id", "name", "organizationId"], Names(Assert.Single(workspaces)));
    }

    public void Dispose()
    {
        _key.Dispose();
        _logs.Dispose();
    }

    private static IEnumerable<string> Names(JsonElement workspace) =>
        workspace.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);

    private static IReadOnlyList<string?> Permissions(JsonElement workspace) =>
        [.. workspace.GetProperty("permissions").EnumerateArray().Select(token => token.GetString())];

    private ApiFactory Start() => new(database.Api, _logs) { Jwks = new TestJwks(_key) };

    private async Task<Guid> FoundAsync(HttpClient client, Guid person)
    {
        var reference = Guid.CreateVersion7();
        using var request = Request(HttpMethod.Post, "/api/v1/organizations", person);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { organizationId = reference, organizationName = "Kouassi BTP", workspaceName = "Kouassi BTP" }),
            Encoding.UTF8,
            "application/json");
        using var response = await client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return reference;
    }

    private async Task<IReadOnlyList<JsonElement>> ListAsync(HttpClient client, Guid person)
    {
        using var request = Request(HttpMethod.Get, "/api/v1/workspaces", person);
        using var response = await client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return [.. body.RootElement.EnumerateArray().Select(workspace => workspace.Clone())];
    }

    private HttpRequestMessage Request(HttpMethod method, string path, Guid person)
    {
        var claims = TestTokens.Claims();
        claims["sub"] = person.ToString("D");
        claims["contact_confirmed"] = true;
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", database.Sign(claims, _key));
        return request;
    }
}
