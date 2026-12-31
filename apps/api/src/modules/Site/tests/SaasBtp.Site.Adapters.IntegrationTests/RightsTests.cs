namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>What a person may do in a workspace, asked by the policies of <c>site</c> through its own functions.</summary>
public sealed class RightsTests(SiteDatabase database)
{
    private const string WithoutCreateSite = "delete from access.role_permissions where permission = 'create_site'";

    [Fact]
    public async Task INV_ACCESS_14_WithoutThePermissionASiteAndAScopeAreRefusedByThePolicy()
    {
        var company = await Company.FoundAsync(database);
        var participant = await company.AddParticipantAsync();
        var stranger = (await Company.FoundAsync(database)).Owner;

        await RefusedAsync(company, participant, () => database.AsAsync(participant.UserId));
        await RefusedAsync(company, stranger, () => database.AsAsync(stranger.UserId));

        // The same owner, once the role no longer allows it.
        await RefusedAsync(company, company.Owner, () => database.AfterAsync(WithoutCreateSite, company.Owner.UserId));
        await company.CreateSiteAsync();
    }

    /// <summary>An owner whose access has ended keeps the role, and may no longer create.</summary>
    [Fact]
    public async Task INV_ACCESS_14_OnceTheirAccessHasEndedAnOwnerIsRefused()
    {
        var company = await Company.FoundAsync(database);
        await company.EndAccessAsync(company.Owner);

        await RefusedAsync(company, company.Owner, () => database.AsAsync(company.Owner.UserId));
    }

    /// <summary>Reading one's scope asks for taking part in the workspace, and not for the permission to create.</summary>
    [Fact]
    public async Task INV_ACCESS_14_AnAuthorWhoMayNoLongerCreateStillReadsTheirRecords()
    {
        var company = await Company.FoundAsync(database);
        var reference = await company.CreateSiteAsync();

        await using (var session = await database.AfterAsync(WithoutCreateSite, company.Owner.UserId))
        {
            Assert.False(await session.ScalarAsync<bool>("select site.may_in_workspace('create_site', @id)", ("id", company.WorkspaceId)));
            Assert.Equal(Rows.All, await session.RowsAsync(reference));
        }

        await RefusedAsync(company, company.Owner, () => database.AfterAsync(WithoutCreateSite, company.Owner.UserId));
    }

    /// <summary>The functions of <c>site</c> answer as those of Access they delegate to.</summary>
    [Fact]
    public async Task ADR_ARCH_095_TheFunctionsOfSiteAnswerAsThoseOfAccess()
    {
        var company = await Company.FoundAsync(database);
        var participant = await company.AddParticipantAsync();
        var stranger = (await Company.FoundAsync(database)).Owner;

        foreach (var (subject, takesPart, creates) in new (Guid?, bool, bool)[]
        {
            (company.Owner.UserId, true, true), (participant.UserId, true, false), (stranger.UserId, false, false), (null, false, false),
        })
        {
            await using var session = await database.AsAsync(subject);
            foreach (var schema in new[] { "site", "access" })
            {
                Assert.Equal(takesPart, await session.ScalarAsync<bool>($"select {schema}.may_act_in(@id)", ("id", company.WorkspaceId)));
                Assert.Equal(creates, await session.ScalarAsync<bool>($"select {schema}.may_in_workspace('create_site', @id)", ("id", company.WorkspaceId)));
                Assert.False(await session.ScalarAsync<bool>($"select {schema}.may_in_workspace('unknown', @id)", ("id", company.WorkspaceId)));
            }

            Assert.Equal(takesPart, await session.ScalarAsync<bool>(
                "select site.may_read_site(@id, @site)", ("id", company.WorkspaceId), ("site", Guid.CreateVersion7())));
        }
    }

    [Fact]
    public async Task ADR_ARCH_096_HoldingTheRightsTakesTheTwoSharedLocks()
    {
        const string locks = """
            select coalesce(string_agg(l.classid || ':' || l.objid || ':' || l.mode, ' ' order by l.classid desc), '')
            from pg_locks l where l.locktype = 'advisory' and l.pid = pg_backend_pid() and l.granted
            """;
        var company = await Company.FoundAsync(database);

        await using (var session = await database.AsAsync(company.Owner.UserId))
        {
            Assert.True(await session.ScalarAsync<bool>("select site.hold_rights()"));
            var key = await session.ScalarAsync<long>(
                "select access.rights_key(@id)::bigint & 4294967295", ("id", company.Owner.ProfileId));
            Assert.Equal($"96:0:ShareLock 95:{key}:ShareLock", await session.ScalarAsync<string>(locks));
        }

        await using var nobody = await database.AsAsync(Guid.NewGuid());
        Assert.False(await nobody.ScalarAsync<bool>("select site.hold_rights()"));
        Assert.Equal("96:0:ShareLock", await nobody.ScalarAsync<string>(locks));
    }

    /// <summary>Each statement in a transaction of its own, since a refusal ends the one it is in.</summary>
    private static async Task RefusedAsync(Company company, Person person, Func<Task<Session>> begin)
    {
        await using (var session = await begin())
        {
            await Refusal.ByPolicyAsync("sites", () => session.InsertSiteAsync(Guid.CreateVersion7(), company.WorkspaceId, person.Actor));
        }

        await using (var session = await begin())
        {
            await Refusal.ByPolicyAsync(
                "creation_scopes", () => session.InsertScopeAsync(Guid.CreateVersion7(), company.WorkspaceId, person.Actor));
        }
    }
}
