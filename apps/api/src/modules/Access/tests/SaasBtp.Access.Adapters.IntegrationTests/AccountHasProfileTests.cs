using Npgsql;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// <c>access.account_has_profile</c>, the one fact of Access the Identity module reads (ADR-ARCH-054
/// decision 1; BP-002 contract.md §1, §6, §9), and the one read it gives <c>saasbtp_identity</c>:
/// <c>access.profiles(user_id)</c>, nothing else of Access, and no write (INV-ACCESS-01).
/// </summary>
/// <remarks>
/// Every statement as <c>saasbtp_identity</c> runs in a transaction of its own that sets no
/// <c>app.user_id</c>: Identity's flows have no subject (ADR-ARCH-053 decision 3).
/// </remarks>
public sealed class AccountHasProfileTests(AccessDatabase database)
{
    /// <summary>The tables of Access other than the profiles, none of which <c>saasbtp_identity</c> reads.</summary>
    private static readonly string[] OtherTables =
        ["founding_references", "memberships", "organizations", "ownerships", "role_permissions", "roles", "workspace_accesses", "workspaces"];

    [Fact]
    public async Task BP002_AC_49_AnAccountThatNeverTookPartInARelationHasNoProfile()
    {
        var founder = await Founding.CommitAsync(database);
        var account = Guid.NewGuid();

        Assert.False(await HasProfileAsync(account));
        Assert.True(await HasProfileAsync(founder.UserId));
    }

    [Fact]
    public async Task BP002_AC_59_AnAccountWhoseEveryRelationHasEndedHasAProfile()
    {
        // No process ends a relation yet: the person's profile, the membership and the workspace
        // access they once held in another founder's company are written, then ended, as the
        // container's superuser, past the policies.
        var company = await Founding.CommitAsync(database);
        var account = Guid.NewGuid();
        var profile = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var access = Guid.CreateVersion7();
        await using (var session = await Session.BeginAsync(database.Superuser, subject: null))
        {
            await session.InsertProfileAsync(profile, account);
            await session.InsertMembershipAsync(membership, profile, company.OrganizationId);
            await session.InsertAccessAsync(access, profile, company.WorkspaceId, company.OrganizationId);
            await session.ExecuteAsync("update access.memberships set ended_at = now() where id = @id", ("id", membership));
            await session.ExecuteAsync("update access.workspace_accesses set ended_at = now() where id = @id", ("id", access));
            await session.CommitAsync();
        }

        Assert.Equal(0L, await database.CountAsSuperuserAsync(
            """
            select (select count(*) from access.memberships m where m.profile_id = @profile and m.ended_at is null)
                 + (select count(*) from access.workspace_accesses a where a.profile_id = @profile and a.ended_at is null)
                 + (select count(*) from access.ownerships o where o.profile_id = @profile)
            """,
            ("profile", profile)));

        Assert.True(await HasProfileAsync(account));
    }

    [Fact]
    public async Task BP002_AC_59_AnAccountThatTakesPartInARelationHasAProfile()
    {
        var founder = await Founding.CommitAsync(database);

        Assert.True(await HasProfileAsync(founder.UserId));
    }

    [Fact]
    public async Task INV_ACCESS_01_TheIdentityRoleReadsOnlyTheUserIdOfTheProfiles()
    {
        var founder = await Founding.CommitAsync(database);

        // The policy for saasbtp_identity admits every row, without a subject.
        await using (var session = await Session.BeginAsync(database.Identity, subject: null))
        {
            Assert.Equal(
                founder.UserId,
                await session.ScalarAsync<Guid>("select user_id from access.profiles where user_id = @user", ("user", founder.UserId)));
        }

        string[] refused =
        [
            "select id from access.profiles",
            "select * from access.profiles",
            .. OtherTables.Select(table => $"select count(*) from access.{table}"),
            "select access.may_act_in(gen_random_uuid())",
            "select access.current_profile_id()",
        ];

        foreach (var sql in refused)
        {
            Assert.True(
                await RefusalAsIdentityAsync(sql) == PostgresErrorCodes.InsufficientPrivilege,
                $"saasbtp_identity was not refused: {sql}");
        }
    }

    [Fact]
    public async Task INV_ACCESS_01_TheIdentityRoleWritesNothingInAccess()
    {
        var founder = await Founding.CommitAsync(database);

        string[] writes =
        [
            "insert into access.profiles (id, user_id, created_at, created_by, aggregate_version) "
                + "values (gen_random_uuid(), gen_random_uuid(), now(), 'integration-test', 1)",
            "update access.profiles set user_id = gen_random_uuid() where user_id = @user",
            "delete from access.profiles where user_id = @user",
            "truncate access.profiles",
            "insert into access.memberships (id, profile_id, organization_id, created_at, created_by, aggregate_version) "
                + "values (gen_random_uuid(), @profile, @organization, now(), 'integration-test', 1)",
        ];

        foreach (var sql in writes)
        {
            Assert.True(
                await RefusalAsIdentityAsync(sql, ("user", founder.UserId), ("profile", founder.ProfileId), ("organization", founder.OrganizationId))
                    == PostgresErrorCodes.InsufficientPrivilege,
                $"saasbtp_identity was not refused: {sql}");
        }

        Assert.Equal(1L, await database.CountAsSuperuserAsync(
            "select count(*) from access.profiles where id = @id and user_id = @user",
            ("id", founder.ProfileId),
            ("user", founder.UserId)));
        Assert.Equal(1L, await database.CountAsSuperuserAsync(
            "select count(*) from access.memberships where profile_id = @profile",
            ("profile", founder.ProfileId)));
    }

    /// <summary>
    /// The grant test of ADR-ARCH-054 decision 9: on schema <c>access</c>, <c>saasbtp_identity</c> holds
    /// usage, the select of <c>profiles.user_id</c> and the execution of <c>account_has_profile</c>, and
    /// nothing else, every privilege read one by one from the catalogue (PostgreSQL 17's
    /// <c>maintain</c> included); its one policy is a select on the profiles that admits every row, for
    /// that role alone; and the function is the one decision 1 describes.
    /// </summary>
    [Fact]
    public async Task Adr054_TheIdentityRoleHoldsOnlyTheFunctionAndTheProfilesUserIdOnAccess()
    {
        var held = await ReadAsSuperuserAsync("""
            select privilege || ' on schema ' || n.nspname
            from pg_namespace n
            cross join unnest(array['usage', 'create']) privilege
            where n.nspname = 'access' and has_schema_privilege('saasbtp_identity', n.oid, privilege)
            union all
            select privilege || ' on ' || n.nspname || '.' || c.relname
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            cross join unnest(array['select', 'insert', 'update', 'delete', 'truncate', 'references', 'trigger', 'maintain']) privilege
            where n.nspname = 'access' and c.relkind in ('r', 'p', 'v', 'm', 'f')
              and has_table_privilege('saasbtp_identity', c.oid, privilege)
            union all
            select privilege || ' on ' || n.nspname || '.' || c.relname || '.' || a.attname
            from pg_attribute a
            join pg_class c on c.oid = a.attrelid
            join pg_namespace n on n.oid = c.relnamespace
            cross join unnest(array['select', 'insert', 'update', 'references']) privilege
            where n.nspname = 'access' and c.relkind in ('r', 'p', 'v', 'm', 'f') and a.attnum > 0 and not a.attisdropped
              and case when c.relkind in ('r', 'p', 'v', 'm', 'f') then has_column_privilege('saasbtp_identity', c.oid, a.attnum, privilege) else false end
            union all
            select privilege || ' on sequence ' || n.nspname || '.' || c.relname
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            cross join unnest(array['usage', 'select', 'update']) privilege
            where n.nspname = 'access'
              and case when c.relkind = 'S' then has_sequence_privilege('saasbtp_identity', c.oid, privilege) else false end
            union all
            select 'execute on ' || n.nspname || '.' || p.proname
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'access' and has_function_privilege('saasbtp_identity', p.oid, 'execute')
            union all
            select 'member of ' || r.rolname
            from pg_auth_members m
            join pg_roles r on r.oid = m.roleid
            where m.member = 'saasbtp_identity'::regrole
            order by 1
            """);

        Assert.Equal(
            ["execute on access.account_has_profile", "select on access.profiles.user_id", "usage on schema access"],
            held);

        // Every policy of access that applies to saasbtp_identity, by name or through PUBLIC (role 0).
        var policies = await ReadAsSuperuserAsync("""
            select c.relname || ':' || p.polname || ':' || p.polcmd::text || ':' || p.polpermissive || ':'
                || coalesce(pg_get_expr(p.polqual, p.polrelid), '') || ':'
                || coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '') || ':'
                || (select string_agg(case when o = 0 then 'public' else o::regrole::text end, ',' order by o)
                    from unnest(p.polroles) o)
            from pg_policy p
            join pg_class c on c.oid = p.polrelid
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'access'
              and (0 = any(p.polroles) or 'saasbtp_identity'::regrole::oid = any(p.polroles))
            order by 1
            """);

        Assert.Equal(["profiles:profiles__identity_select:r:true:true::saasbtp_identity"], policies);

        var function = await ReadAsSuperuserAsync("""
            select l.lanname || ':' || p.provolatile::text || ':' || p.prosecdef || ':'
                || coalesce(array_to_string(p.proconfig, ','), '') || ':'
                || p.prorettype::regtype::text || ':' || pg_get_function_identity_arguments(p.oid)
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            join pg_language l on l.oid = p.prolang
            where n.nspname = 'access' and p.proname = 'account_has_profile'
            """);

        Assert.Equal(["sql:s:false:search_path=\"\":boolean:account_id uuid"], function);
    }

    /// <summary>The function's answer for <paramref name="account"/>, as <c>saasbtp_identity</c>, without a subject.</summary>
    private async Task<bool> HasProfileAsync(Guid account)
    {
        await using var session = await Session.BeginAsync(database.Identity, subject: null);
        return await session.ScalarAsync<bool>("select access.account_has_profile(@account)", ("account", account));
    }

    /// <summary>The SQLSTATE of the error <paramref name="sql"/> raises as <c>saasbtp_identity</c>, without a subject.</summary>
    private async Task<string> RefusalAsIdentityAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var session = await Session.BeginAsync(database.Identity, subject: null);
        var refusal = await Assert.ThrowsAsync<PostgresException>(() => session.ExecuteAsync(sql, parameters));
        return refusal.SqlState;
    }

    private async Task<List<string>> ReadAsSuperuserAsync(string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
