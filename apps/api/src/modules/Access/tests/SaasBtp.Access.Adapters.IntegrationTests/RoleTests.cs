using Npgsql;
using SaasBtp.Access.Domain.Permissions;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// The offered roles and what they allow, <c>access.roles</c> and <c>access.role_permissions</c>, as the migration wrote them
/// (ADR-ARCH-095 sections 1 and 2; contract.md BP-006 §5): their rows, their checks and who reads or writes them.
/// </summary>
public sealed class RoleTests(AccessDatabase database)
{
    private static readonly string[] Offered = ["administrator", "authorized_works_manager", "collaborator", "owner"];

    /// <summary>A person with no profile yet reads them like any other.</summary>
    [Fact]
    public async Task AnySubjectReadsTheOfferedRolesAndWhatTheyAllow()
    {
        await using var session = await database.AsAsync(Guid.NewGuid());

        Assert.Equal(
            "administrator:create_site/workspace,authorized_works_manager:create_site/workspace,collaborator:,owner:create_site/workspace",
            await session.ScalarAsync<string>("""
                select string_agg(token || ':' || allowed, ',' order by token)
                from (
                  select r.token, coalesce(string_agg(p.permission || '/' || p.level, '+' order by p.permission), '') as allowed
                  from access.roles r
                  left join access.role_permissions p on p.role_id = r.id
                  where r.organization_id is null
                  group by r.token
                ) roles
                """));
        Assert.Equal(4L, await session.CountAsync("select count(*) from access.roles"));
        Assert.Equal(3L, await session.CountAsync("select count(*) from access.role_permissions"));
    }

    [Fact]
    public async Task WithoutASubjectNoRoleIsRead()
    {
        await using var session = await database.AsAsync(null);

        Assert.Equal(0L, await session.CountAsync("select count(*) from access.roles"));
        Assert.Equal(0L, await session.CountAsync("select count(*) from access.role_permissions"));
    }

    [Theory]
    [InlineData("insert into access.roles (id, token) values (gen_random_uuid(), 'owner')")]
    [InlineData("update access.roles set token = 'owner'")]
    [InlineData("delete from access.roles")]
    [InlineData("insert into access.role_permissions (id, role_id, permission, level) select gen_random_uuid(), id, 'create_site', 'workspace' from access.roles where token = 'collaborator'")]
    [InlineData("update access.role_permissions set permission = 'create_site'")]
    [InlineData("delete from access.role_permissions")]
    public async Task TheApiWritesNoRole(string statement)
    {
        var founder = await Founding.CommitAsync(database);

        Assert.Equal(
            PostgresErrorCodes.InsufficientPrivilege,
            await Session.RefusalAsync(database.Api, founder.UserId, session => session.ExecuteAsync(statement)));
    }

    /// <summary>
    /// The database admits exactly the pairs of token and level that the domain lists, for each role. Each is tried as the
    /// superuser, past the policies, in a transaction rolled back.
    /// </summary>
    [Fact]
    public async Task TheCheckAdmitsExactlyThePairsOfTheDomain()
    {
        string[] tokens = [.. PermissionList.All.Select(PermissionList.TokenOf), "invite_person", "withdraw_person", "give_role", "unknown_token"];
        var listed = PermissionList.All.Select(permission => (Token: PermissionList.TokenOf(permission), Level: LevelToken(PermissionList.LevelOf(permission)))).ToHashSet();

        foreach (var role in Offered)
        {
            foreach (var token in tokens)
            {
                foreach (var level in new[] { "workspace", "organization", "site" })
                {
                    await using var session = await Session.BeginAsync(database.Superuser, subject: null);
                    await session.ExecuteAsync("delete from access.role_permissions");
                    var insert = () => session.ExecuteAsync(
                        "insert into access.role_permissions (id, role_id, permission, level) select gen_random_uuid(), id, @token, @level from access.roles where token = @role",
                        ("token", token), ("level", level), ("role", role));

                    if (listed.Contains((token, level)))
                    {
                        Assert.Equal(1, await insert());
                    }
                    else
                    {
                        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(insert)).SqlState);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("insert into access.roles (id, token) values (gen_random_uuid(), null)")]
    [InlineData("update access.role_permissions set permission = null")]
    [InlineData("update access.role_permissions set level = null")]
    [InlineData("update access.role_permissions set role_id = null")]
    public async Task ANullTokenPermissionLevelOrRoleIsRefused(string statement) =>
        Assert.Equal(PostgresErrorCodes.NotNullViolation, await SuperuserRefusalAsync(statement));

    /// <summary>The organization of an offered role is null, and two nulls count as equal in the key.</summary>
    [Fact]
    public async Task ASecondOfferedRoleOfTheSameTokenIsRefused() =>
        Assert.Equal(
            PostgresErrorCodes.UniqueViolation,
            await SuperuserRefusalAsync("insert into access.roles (id, token) values (gen_random_uuid(), 'owner')"));

    [Fact]
    public async Task ARoleThatIsNotOfferedIsRefused()
    {
        Assert.Equal(
            PostgresErrorCodes.CheckViolation,
            await SuperuserRefusalAsync("insert into access.roles (id, token) values (gen_random_uuid(), 'site_foreman')"));
        Assert.Equal(
            PostgresErrorCodes.CheckViolation,
            await SuperuserRefusalAsync("insert into access.roles (id, organization_id, token) values (gen_random_uuid(), gen_random_uuid(), 'owner')"));
    }

    /// <summary>The migrator's policies are limited to the offered roles: the check aside, a company's own role is refused to it.</summary>
    [Fact]
    public async Task TheMigratorWritesTheOfferedRolesOnly()
    {
        await using (var writing = await Session.BeginAsync(database.Migrator, subject: null))
        {
            Assert.Equal(4L, await writing.CountAsync("select count(*) from access.roles"));
            Assert.Equal(3, await writing.ExecuteAsync("update access.role_permissions set level = 'workspace'"));
        }

        // In a transaction of its own, which holds no other table: tests that run beside this one lock the two in turn.
        await using var session = await Session.BeginAsync(database.Migrator, subject: null);
        await session.ExecuteAsync("alter table access.roles drop constraint ck_roles__offered");

        var refusal = await Assert.ThrowsAsync<PostgresException>(() => session.ExecuteAsync(
            "insert into access.roles (id, organization_id, token) values (gen_random_uuid(), gen_random_uuid(), 'owner')"));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
    }

    private async Task<string> SuperuserRefusalAsync(string statement)
    {
        await using var session = await Session.BeginAsync(database.Superuser, subject: null);
        return (await Assert.ThrowsAsync<PostgresException>(() => session.ExecuteAsync(statement))).SqlState;
    }

    /// <summary>A level as <c>access.role_permissions</c> stores it.</summary>
    private static string LevelToken(PermissionLevel level) => level switch
    {
        PermissionLevel.Workspace => "workspace",
        PermissionLevel.Organization => "organization",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "A level has no token."),
    };
}
