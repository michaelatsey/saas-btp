namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// What the catalog of the migrated database holds for the Access tables and functions:
/// row level security and the policies of contract.md §5 (its test of §7), and the execute
/// privilege on the published functions (ADR-ARCH-028 and ADR-ARCH-032, Consequences).
/// </summary>
public sealed class CatalogTests(AccessDatabase database)
{
    /// <summary>The commands contract.md §5 gives a policy for <c>saasbtp_api</c>, per Access table.</summary>
    private static readonly SortedDictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["founding_references"] = "insert,select",
        ["memberships"] = "insert,select",
        ["organizations"] = "insert,select",
        ["ownerships"] = "insert,select",
        ["profiles"] = "insert,select",
        ["role_permissions"] = "select",
        ["roles"] = "select",
        ["workspace_accesses"] = "insert,select",
        ["workspaces"] = "insert,select",
    };

    [Fact]
    public async Task PoliciesCoverEveryCommandTheApiUses()
    {
        // A table is listed whatever its policies; a policy applies to saasbtp_api when its roles
        // name it or PUBLIC (role 0), and one for ALL counts for every command. Only a permissive
        // policy admits rows, so the commands covered are its; restrictive ones are listed apart,
        // and none is expected.
        const string sql = """
            with applying as (
                select p.polrelid, p.polpermissive, command
                from pg_policy p
                cross join lateral unnest(case p.polcmd
                    when 'r' then array['select']
                    when 'a' then array['insert']
                    when 'w' then array['update']
                    when 'd' then array['delete']
                    else array['select', 'insert', 'update', 'delete'] end) as command
                where 0 = any(p.polroles) or 'saasbtp_api'::regrole::oid = any(p.polroles)
            )
            select c.relname || ':' || c.relrowsecurity || ':' || c.relforcerowsecurity
                || ':' || coalesce((select string_agg(distinct a.command, ',' order by a.command)
                                    from applying a where a.polrelid = c.oid and a.polpermissive), '')
                || ':' || coalesce((select string_agg(distinct a.command, ',' order by a.command)
                                    from applying a where a.polrelid = c.oid and not a.polpermissive), '')
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'access' and c.relkind in ('r', 'p')
            order by c.relname
            """;

        var actual = await ReadAsync(sql);

        Assert.Equal(Expected.Select(entry => $"{entry.Key}:true:true:{entry.Value}:"), actual);
    }

    [Fact]
    public async Task Adr032_PublicHoldsNoExecuteOnAccessFunctions()
    {
        // The privileges each function holds, its owner's defaults when it has none recorded.
        const string sql = """
            select p.proname || ':' ||
                exists (select 1 from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                        where a.grantee = 0 and a.privilege_type = 'EXECUTE') || ':' ||
                has_function_privilege('saasbtp_api', p.oid, 'execute')
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'access'
            order by p.proname
            """;

        var actual = await ReadAsync(sql);

        // account_has_profile is published to saasbtp_identity alone (ADR-ARCH-054 decision 1).
        Assert.Equal(
            [
                "account_has_profile:false:false", "current_profile_id:false:true", "hold_rights:false:true",
                "may_act_in:false:true", "may_in_workspace:false:true", "rights_key:false:true",
            ],
            actual);
    }

    /// <summary>
    /// The functions of ADR-ARCH-095 section 5 and ADR-ARCH-096 decision 1: <c>security invoker</c>, their volatility, and
    /// execute granted to <c>saasbtp_api</c> and to no other role than their owner.
    /// </summary>
    [Fact]
    public async Task Adr095_ThePermissionFunctionsRunAsTheirCallerAndAreGrantedToTheApiOnly()
    {
        const string sql = """
            select p.proname || '(' || pg_get_function_identity_arguments(p.oid) || '):' || p.prorettype::regtype
                || ':definer=' || p.prosecdef || ':' || p.provolatile::text || ':'
                || (select string_agg(a.grantee::regrole::text, ',' order by a.grantee::regrole::text)
                    from aclexplode(p.proacl) a
                    where a.privilege_type = 'EXECUTE' and a.grantee <> p.proowner)
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'access' and p.proname in ('may_in_workspace', 'rights_key', 'hold_rights')
            order by p.proname
            """;

        Assert.Equal(
            [
                "hold_rights():boolean:definer=false:v:saasbtp_api",
                "may_in_workspace(permission text, workspace_id uuid):boolean:definer=false:s:saasbtp_api",
                "rights_key(profile_id uuid):integer:definer=false:i:saasbtp_api",
            ],
            await ReadAsync(sql));
    }

    /// <summary>
    /// No policy of a table of Access calls the question, or it would call itself (ADR-ARCH-095 section 7): the one function
    /// that these policies depend on is <c>current_profile_id</c>, whose body calls no function of Access.
    /// </summary>
    [Fact]
    public async Task Adr095_NoPolicyOfATableThatTheQuestionReadsCallsIt()
    {
        const string called = """
            select distinct f.proname::text
            from pg_policy p
            join pg_class c on c.oid = p.polrelid
            join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
            join pg_proc f on f.oid = d.refobjid
            join pg_namespace n on n.oid = f.pronamespace
            where c.relnamespace = 'access'::regnamespace and n.nspname <> 'pg_catalog'
            order by 1
            """;
        const string callees = """
            select f.proname::text
            from pg_proc f
            where f.pronamespace = 'access'::regnamespace
              and (select prosrc from pg_proc where oid = 'access.current_profile_id()'::regprocedure) ~ ('\m' || f.proname || '\M')
            """;

        Assert.Equal(["current_profile_id"], await ReadAsync(called));
        Assert.Empty(await ReadAsync(callees));
    }

    private async Task<List<string>> ReadAsync(string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new Npgsql.NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
