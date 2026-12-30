using Npgsql;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// <c>access.may_in_workspace</c>, what a person may do in a workspace (ADR-ARCH-095 sections 1, 4 and 5; contract.md BP-006 §5,
/// §7), asked as <c>saasbtp_api</c>. What no process creates yet (a person with an access and no role, an ended access, a
/// transfer) is written as the container's superuser.
/// </summary>
public sealed class PermissionTests(AccessDatabase database)
{
    private const string CreateSite = "create_site";

    [Fact]
    public async Task BP006_AC_01_AFounderMayCreateASiteWithNothingToSet()
    {
        var founder = await Founding.CommitAsync(database);

        Assert.True(await MayAsync(founder.UserId, CreateSite, founder.WorkspaceId));
    }

    [Fact]
    public async Task INV_ACCESS_05_AnOwnerWithoutACurrentAccessMayNotCreateASite()
    {
        var founder = await Founding.CommitAsync(database);
        var second = Guid.CreateVersion7();
        await using (var setup = await Session.BeginAsync(database.Superuser, subject: null))
        {
            await setup.InsertWorkspaceAsync(second, founder.OrganizationId, "Second");
            await setup.CommitAsync();
        }

        // Never entered, though they own its organization and may create a site in the first one.
        Assert.True(await MayAsync(founder.UserId, CreateSite, founder.WorkspaceId));
        Assert.False(await MayAsync(founder.UserId, CreateSite, second));

        // Entered, then ended: the ownership is unchanged.
        await EndAccessAsync(founder.AccessId);
        Assert.False(await MayAsync(founder.UserId, CreateSite, founder.WorkspaceId));
    }

    [Fact]
    public async Task INV_ACCESS_12_AnOwnershipThatNoOrganizationReferencesGivesNothing()
    {
        var founder = await Founding.CommitAsync(database);
        var other = await Founding.CommitAsync(database);
        await EnterAsync(other, founder);
        await InsertOwnershipAsync(other, founder);

        await using var session = await database.AsAsync(other.UserId);
        Assert.True(await session.MayActInAsync(founder.WorkspaceId));
        Assert.False(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));
    }

    [Fact]
    public async Task INV_ACCESS_12_TheOwnerRoleMovesWithTheOwnership()
    {
        var former = await Founding.CommitAsync(database);
        var next = await Founding.CommitAsync(database);
        await EnterAsync(next, former);
        var ownership = await InsertOwnershipAsync(next, former);
        Assert.False(await MayAsync(next.UserId, CreateSite, former.WorkspaceId));

        await database.AsSuperuserAsync(
            "update access.organizations set current_ownership_id = @ownership where id = @id",
            ("ownership", ownership), ("id", former.OrganizationId));

        Assert.True(await MayAsync(next.UserId, CreateSite, former.WorkspaceId));
        await using var session = await database.AsAsync(former.UserId);
        Assert.True(await session.MayActInAsync(former.WorkspaceId));
        Assert.False(await session.MayInWorkspaceAsync(CreateSite, former.WorkspaceId));
    }

    /// <summary>What Owner allows is read from its rows, like any other role (ADR-ARCH-095 section 4). Rolled back.</summary>
    [Fact]
    public async Task INV_ACCESS_12_APermissionTakenOutOfTheOwnersRowsIsRefusedToTheOwner()
    {
        var founder = await Founding.CommitAsync(database);
        await using var session = await Session.BeginAsync(database.Superuser, founder.UserId);
        await session.ExecuteAsync("set local role saasbtp_api");
        Assert.True(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));

        await session.ExecuteAsync("reset role");
        Assert.Equal(1, await session.ExecuteAsync(
            "delete from access.role_permissions where permission = @token and role_id = (select id from access.roles where token = 'owner')",
            ("token", CreateSite)));
        await session.ExecuteAsync("set local role saasbtp_api");

        Assert.True(await session.MayActInAsync(founder.WorkspaceId));
        Assert.False(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));
    }

    [Fact]
    public async Task INV_ACCESS_14_APersonWithAnAccessAndNoRoleMayNotCreateASite()
    {
        var founder = await Founding.CommitAsync(database);
        var member = await Founding.CommitAsync(database);
        await EnterAsync(member, founder);

        await using var session = await database.AsAsync(member.UserId);
        Assert.True(await session.MayActInAsync(founder.WorkspaceId));
        Assert.False(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));

        // The role they hold in their own company gives nothing in this one.
        Assert.True(await session.MayInWorkspaceAsync(CreateSite, member.WorkspaceId));
    }

    /// <summary>A withdrawal holds at once: within one transaction, the next question sees it.</summary>
    [Fact]
    public async Task INV_ACCESS_14_AWithdrawnAccessIsRefusedAtTheNextQuestion()
    {
        var founder = await Founding.CommitAsync(database);
        await using var session = await database.AsAsync(founder.UserId);
        Assert.True(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));

        await EndAccessAsync(founder.AccessId);

        Assert.False(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));
    }

    [Theory]
    [InlineData("unknown_token")]
    [InlineData("CREATE_SITE")]
    [InlineData("create_site ")]
    [InlineData("invite_person")]
    [InlineData("")]
    [InlineData(null)]
    public async Task INV_ACCESS_14_AnUnknownTokenIsFalseForTheOwner(string? token)
    {
        var founder = await Founding.CommitAsync(database);

        Assert.False(await MayAsync(founder.UserId, token, founder.WorkspaceId));
    }

    [Fact]
    public async Task INV_ACCESS_14_CreateSiteAskedOfAnythingButAWorkspaceIsFalse()
    {
        var founder = await Founding.CommitAsync(database);

        await using var session = await database.AsAsync(founder.UserId);
        Guid?[] targets = [founder.OrganizationId, founder.ProfileId, founder.AccessId, Guid.CreateVersion7(), null];
        foreach (var target in targets)
        {
            Assert.False(await session.MayInWorkspaceAsync(CreateSite, target));
        }
    }

    /// <summary>
    /// A token of the company's level is false when asked of a workspace, though Owner's rows hold it. No such token is listed
    /// today, so the test lifts the check in a transaction that is rolled back.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_14_AKnownTokenAskedAtAnotherLevelIsFalse()
    {
        var founder = await Founding.CommitAsync(database);
        await using var session = await Session.BeginAsync(database.Superuser, founder.UserId);
        await session.ExecuteAsync("alter table access.role_permissions drop constraint ck_role_permissions__permission_level");
        Assert.Equal(1, await session.ExecuteAsync(
            """
            insert into access.role_permissions (id, role_id, permission, level)
            select @id, r.id, 'invite_person', 'organization' from access.roles r where r.token = 'owner'
            """,
            ("id", Guid.CreateVersion7())));
        await session.ExecuteAsync("set local role saasbtp_api");

        Assert.Equal(1L, await session.CountAsync("select count(*) from access.role_permissions where permission = 'invite_person'"));
        Assert.True(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));
        Assert.False(await session.MayInWorkspaceAsync("invite_person", founder.WorkspaceId));
    }

    [Fact]
    public async Task INV_ACCESS_14_WithoutASubjectNothingIsAllowed()
    {
        var founder = await Founding.CommitAsync(database);

        await using var session = await database.AsAsync(null);
        Assert.False(await session.MayInWorkspaceAsync(CreateSite, founder.WorkspaceId));
        Assert.False(await MayAsync(Guid.NewGuid(), CreateSite, founder.WorkspaceId));
        Assert.Equal(PostgresErrorCodes.InvalidTextRepresentation, await RefusalOfRawSubjectAsync(founder.WorkspaceId));
    }

    private async Task<string> RefusalOfRawSubjectAsync(Guid workspace)
    {
        await using var session = await database.AsRawAsync("not-a-uuid");
        return (await Assert.ThrowsAsync<PostgresException>(() => session.MayInWorkspaceAsync(CreateSite, workspace))).SqlState;
    }

    private async Task<bool> MayAsync(Guid subject, string? token, Guid workspace)
    {
        await using var session = await database.AsAsync(subject);
        return await session.MayInWorkspaceAsync(token, workspace);
    }

    /// <summary>Gives <paramref name="person"/> a current access to the workspace of <paramref name="company"/>, and nothing else.</summary>
    private async Task EnterAsync(Founding person, Founding company)
    {
        await using var setup = await Session.BeginAsync(database.Superuser, subject: null);
        await setup.InsertAccessAsync(Guid.CreateVersion7(), person.ProfileId, company.WorkspaceId, company.OrganizationId);
        await setup.CommitAsync();
    }

    /// <summary>Inserts an ownership of <paramref name="company"/> that names <paramref name="person"/>, which the organization does not reference.</summary>
    private async Task<Guid> InsertOwnershipAsync(Founding person, Founding company)
    {
        var ownership = Guid.CreateVersion7();
        await using var setup = await Session.BeginAsync(database.Superuser, subject: null);
        await setup.InsertOwnershipAsync(ownership, person.ProfileId, company.OrganizationId);
        await setup.CommitAsync();
        return ownership;
    }

    private Task<int> EndAccessAsync(Guid access) =>
        database.AsSuperuserAsync("update access.workspace_accesses set ended_at = now() where id = @id", ("id", access));
}
