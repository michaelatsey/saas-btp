using Npgsql;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>A person of these tests: the subject's identifier and their Access profile.</summary>
internal sealed record Person(Guid UserId, Guid ProfileId)
{
    /// <summary>The Actor that the domain writes for them.</summary>
    public string Actor => UserId.ToString();
}

/// <summary>
/// A company, its one workspace and its owner, who holds <c>create_site</c> there. Access's rows are written by
/// the superuser: no module references another, and other participants cannot be added by the API yet
/// (contract.md BP-006 §7).
/// </summary>
internal sealed record Company(SiteDatabase Database, Person Owner, Guid OrganizationId, Guid WorkspaceId)
{
    /// <summary>A new company, of a new person or of <paramref name="owner"/>.</summary>
    public static async Task<Company> FoundAsync(SiteDatabase database, Person? owner = null)
    {
        var person = owner ?? new Person(Guid.NewGuid(), Guid.CreateVersion7());
        var company = new Company(database, person, Guid.CreateVersion7(), Guid.CreateVersion7());
        var ownership = Guid.CreateVersion7();

        await using var session = await database.AsSuperuserAsync();
        if (owner is null)
        {
            await InsertAsync(session, "profiles", ("id", person.ProfileId), ("user_id", person.UserId));
        }

        await InsertAsync(session, "ownerships", ("id", ownership), ("profile_id", person.ProfileId), ("organization_id", company.OrganizationId));
        await InsertAsync(
            session, "organizations",
            ("id", company.OrganizationId), ("name", "Kouassi BTP"), ("status", "declared"), ("current_ownership_id", ownership));
        await company.AdmitAsync(session, person);
        await InsertAsync(session, "workspaces", ("id", company.WorkspaceId), ("organization_id", company.OrganizationId), ("name", "Siège"));
        await session.CommitAsync();
        return company;
    }

    /// <summary>A new person who takes part in the workspace and holds no role there.</summary>
    public async Task<Person> AddParticipantAsync()
    {
        var person = new Person(Guid.NewGuid(), Guid.CreateVersion7());
        await using var session = await Database.AsSuperuserAsync();
        await InsertAsync(session, "profiles", ("id", person.ProfileId), ("user_id", person.UserId));
        await AdmitAsync(session, person);
        await session.CommitAsync();
        return person;
    }

    /// <summary>Ends the access of <paramref name="person"/> to the workspace.</summary>
    public Task EndAccessAsync(Person person) => Database.ChangeAsync(
        "update access.workspace_accesses set ended_at = now() where profile_id = @profile and workspace_id = @workspace",
        ("profile", person.ProfileId), ("workspace", WorkspaceId));

    /// <summary>The owner creates a site, as <c>saasbtp_api</c>, and its reference is returned.</summary>
    public async Task<Guid> CreateSiteAsync()
    {
        var reference = Guid.CreateVersion7();
        await using var session = await Database.AsAsync(Owner.UserId);
        await session.InsertReceiptAsync(reference, Owner.Actor);
        await session.InsertScopeAsync(reference, WorkspaceId, Owner.Actor);
        await session.InsertSiteAsync(reference, WorkspaceId, Owner.Actor);
        await session.CommitAsync();
        return reference;
    }

    private async Task AdmitAsync(Session session, Person person)
    {
        await InsertAsync(
            session, "memberships",
            ("id", Guid.CreateVersion7()), ("profile_id", person.ProfileId), ("organization_id", OrganizationId));
        await InsertAsync(
            session, "workspace_accesses",
            ("id", Guid.CreateVersion7()), ("profile_id", person.ProfileId), ("workspace_id", WorkspaceId), ("organization_id", OrganizationId));
    }

    private static Task<int> InsertAsync(Session session, string table, params (string Name, object? Value)[] values)
    {
        (string Name, object? Value)[] columns =
            [.. values, ("created_at", DateTimeOffset.UtcNow), ("created_by", "integration-test"), ("aggregate_version", 1L)];
        return session.ExecuteAsync(
            $"insert into access.{table} ({string.Join(", ", columns.Select(column => column.Name))}) "
            + $"values ({string.Join(", ", columns.Select(column => "@" + column.Name))})",
            columns);
    }
}

/// <summary>How the tests read a refusal of the database.</summary>
internal static class Refusal
{
    /// <summary>Asserts that a row level security policy refused <paramref name="statement"/>, and not a missing grant.</summary>
    public static async Task ByPolicyAsync(string table, Func<Task> statement)
    {
        var refusal = await Assert.ThrowsAsync<PostgresException>(statement);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
        Assert.Equal($"new row violates row-level security policy for table \"{table}\"", refusal.MessageText);
    }
}
