using Npgsql;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// What each role holds on schema <c>identity</c>, read from the catalogue of the migrated database
/// and checked by behaviour (ADR-ARCH-053 decisions 1, 3 and 5, Consequences): row level security
/// forced on every table; <c>saasbtp_identity</c> reads and writes them and holds nothing elsewhere;
/// <c>saasbtp_api</c> reads three columns of its own subject's authorizations and executes the session
/// function only; Supabase's roles hold nothing. Every table and function of <c>identity</c> is
/// enumerated from the catalogue, so that one a later issue adds is checked when it lands. Beyond
/// <c>identity</c>: neither runtime role holds an attribute ADR-ARCH-028 §1 excludes, a grant option,
/// <c>temporary</c> on the database nor the ownership of any object,
/// and <c>saasbtp_api</c> holds nothing on <c>dbup</c> and <c>public</c> (ADR-ARCH-028 §2 and §3).
/// </summary>
public sealed class GrantTests(IdentityDatabase database)
{
    /// <summary>The two runtime roles: the API's (ADR-ARCH-028) and the identity host's (ADR-ARCH-053 decision 1).</summary>
    private static readonly string[] RuntimeRoles = ["saasbtp_api", "saasbtp_identity"];

    /// <summary>The store tables of #259, which <c>saasbtp_identity</c> reads, writes, updates and deletes.</summary>
    private static readonly string[] StoreTables =
    [
        "account_claims", "account_logins", "account_passkeys", "account_tokens", "accounts",
        "applications", "authorizations", "scopes", "tokens",
    ];

    /// <summary>The columns of the authorization table <c>saasbtp_api</c> may read (ADR-ARCH-053 decision 5).</summary>
    private static readonly string[] ApiColumns = ["id", "status", "subject"];

    /// <summary>
    /// What <c>saasbtp_api</c> holds on <c>identity</c> (ADR-ARCH-053 decision 5), its one function
    /// aside, as <see cref="ApiHeldSql"/> reports it.
    /// </summary>
    private static readonly string[] ApiHeldOnIdentity =
        [.. ApiColumns.Select(column => $"select on authorizations.{column}"), "usage on schema identity"];

    /// <summary>
    /// The tables of <c>identity</c> a decision makes append-only, which <c>saasbtp_identity</c>
    /// reads, inserts and deletes but does not update, each with the decision: "No row is updated, and
    /// none is deleted except by the retention" (#286).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AppendOnly = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["assisted_requests"] = "ADR-ARCH-050 decision 3",
        ["assisted_recovery_records"] = "ADR-ARCH-050 decision 3",
        ["dispute_records"] = "ADR-ARCH-050 decision 3",
    };

    /// <summary>The commands <c>saasbtp_identity</c> runs on every table of <c>identity</c>.</summary>
    private static readonly string[] Commands = ["select", "insert", "update", "delete"];

    /// <summary>
    /// What <c>saasbtp_identity</c> holds outside <c>identity</c>, its one exception (ADR-ARCH-054
    /// decision 1), as <see cref="HeldSql"/> reports it.
    /// </summary>
    private static readonly string[] IdentityRoleHeldOutsideIdentity =
        ["execute on access.account_has_profile", "select on access.profiles.user_id", "usage on schema access"];

    /// <summary>The schemas outside <c>identity</c> on which ADR-ARCH-028 §2 and §3 give <c>saasbtp_api</c> nothing.</summary>
    private static readonly string[] DbupAndPublic = ["dbup", "public"];

    /// <summary>Every schema but <c>identity</c> and PostgreSQL's own.</summary>
    private const string OtherSchemasSql = """
        select n.nspname from pg_namespace n
        where n.nspname <> 'identity' and n.nspname not like 'pg\_%' and n.nspname <> 'information_schema'
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="TheIdentityRoleHoldsNothingOutsideIdentity"/> and of
    /// <see cref="TheApiHoldsNothingOnDbupNorPublic"/>: every privilege the role <c>@role</c> holds on the
    /// schemas <c>@schemas</c>, one row each; <c>create</c> on the current database, which lets a role
    /// create a schema; and every role it is a member of.
    /// </summary>
    private const string HeldSql = """
        select 'create on database ' || current_database()
        where has_database_privilege(@role, current_database(), 'create')
        union all
        select 'usage on schema ' || n.nspname
        from pg_namespace n
        where n.nspname = any(@schemas) and has_schema_privilege(@role, n.oid, 'usage')
        union all
        select 'create on schema ' || n.nspname
        from pg_namespace n
        where n.nspname = any(@schemas) and has_schema_privilege(@role, n.oid, 'create')
        union all
        select privilege || ' on ' || n.nspname || '.' || c.relname
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['select', 'insert', 'update', 'delete', 'truncate', 'references', 'trigger', 'maintain']) privilege
        where n.nspname = any(@schemas) and c.relkind in ('r', 'p', 'v', 'm', 'f')
          and has_table_privilege(@role, c.oid, privilege)
        union all
        select privilege || ' on ' || n.nspname || '.' || c.relname || '.' || a.attname
        from pg_attribute a
        join pg_class c on c.oid = a.attrelid
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['select', 'insert', 'update', 'references']) privilege
        where n.nspname = any(@schemas) and c.relkind in ('r', 'p', 'v', 'm', 'f') and a.attnum > 0 and not a.attisdropped
          and case when c.relkind in ('r', 'p', 'v', 'm', 'f') then has_column_privilege(@role, c.oid, a.attnum, privilege) else false end
        union all
        select privilege || ' on sequence ' || n.nspname || '.' || c.relname
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['usage', 'select', 'update']) privilege
        where n.nspname = any(@schemas)
          and case when c.relkind = 'S' then has_sequence_privilege(@role, c.oid, privilege) else false end
        union all
        select 'execute on ' || n.nspname || '.' || p.proname
        from pg_proc p
        join pg_namespace n on n.oid = p.pronamespace
        where n.nspname = any(@schemas) and has_function_privilege(@role, p.oid, 'execute')
        union all
        select 'member of ' || r.rolname
        from pg_auth_members m
        join pg_roles r on r.oid = m.roleid
        where m.member = @role::regrole
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="SupabaseRolesReadNothingOfIdentity"/>: every privilege the roles
    /// <c>@roles</c> hold on <c>identity</c>, one row each.
    /// </summary>
    private const string SupabaseRolesHeldSql = """
        select r.role || ': usage on schema identity'
        from unnest(@roles) r(role)
        where has_schema_privilege(r.role, 'identity', 'usage') or has_schema_privilege(r.role, 'identity', 'create')
        union all
        select r.role || ': ' || privilege || ' on ' || c.relname
        from unnest(@roles) r(role)
        cross join pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['select', 'insert', 'update', 'delete', 'truncate', 'references', 'trigger', 'maintain']) privilege
        where n.nspname = 'identity' and c.relkind in ('r', 'p', 'v', 'm', 'f')
          and has_table_privilege(r.role, c.oid, privilege)
        union all
        select r.role || ': a column privilege on ' || c.relname || '.' || a.attname
        from unnest(@roles) r(role)
        cross join pg_attribute a
        join pg_class c on c.oid = a.attrelid
        join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'identity' and c.relkind in ('r', 'p', 'v', 'm', 'f') and a.attnum > 0 and not a.attisdropped
          and case when c.relkind in ('r', 'p', 'v', 'm', 'f') then has_column_privilege(r.role, c.oid, a.attnum, 'select, insert, update, references') else false end
        union all
        select r.role || ': a privilege on sequence ' || c.relname
        from unnest(@roles) r(role)
        cross join pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'identity'
          and case when c.relkind = 'S' then has_sequence_privilege(r.role, c.oid, 'usage, select, update') else false end
        union all
        select r.role || ': execute on ' || p.proname
        from unnest(@roles) r(role)
        cross join pg_proc p
        join pg_namespace n on n.oid = p.pronamespace
        where n.nspname = 'identity' and has_function_privilege(r.role, p.oid, 'execute')
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="TheApiReadsOnlyThreeColumnsOfTheAuthorizations"/>: every privilege
    /// <c>saasbtp_api</c> holds on the schema <c>identity</c>, or on a table, a column or a sequence of
    /// it, one row each; <c>create</c> on the current database, which lets a role create a schema; and
    /// every role it is a member of, whatever the membership's options, since one that inherits nothing
    /// is invisible to the privilege functions and still lets it <c>set role</c>.
    /// </summary>
    private const string ApiHeldSql = """
        select 'create on database ' || current_database()
        where has_database_privilege('saasbtp_api', current_database(), 'create')
        union all
        select privilege || ' on schema ' || n.nspname
        from pg_namespace n
        cross join unnest(array['usage', 'create']) privilege
        where n.nspname = 'identity' and has_schema_privilege('saasbtp_api', n.oid, privilege)
        union all
        select privilege || ' on ' || c.relname
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['select', 'insert', 'update', 'delete', 'truncate', 'references', 'trigger', 'maintain']) privilege
        where n.nspname = 'identity' and c.relkind in ('r', 'p', 'v', 'm', 'f')
          and has_table_privilege('saasbtp_api', c.oid, privilege)
        union all
        select privilege || ' on ' || c.relname || '.' || a.attname
        from pg_attribute a
        join pg_class c on c.oid = a.attrelid
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['select', 'insert', 'update', 'references']) privilege
        where n.nspname = 'identity' and c.relkind in ('r', 'p', 'v', 'm', 'f') and a.attnum > 0 and not a.attisdropped
          and case when c.relkind in ('r', 'p', 'v', 'm', 'f') then has_column_privilege('saasbtp_api', c.oid, a.attnum, privilege) else false end
        union all
        select 'a privilege on sequence ' || c.relname
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'identity'
          and case when c.relkind = 'S' then has_sequence_privilege('saasbtp_api', c.oid, 'usage, select, update') else false end
        union all
        select 'member of ' || r.rolname
        from pg_auth_members m
        join pg_roles r on r.oid = m.roleid
        where m.member = 'saasbtp_api'::regrole
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="TheIdentityRoleHoldsNoCreateNorOtherTablePrivilegeOnIdentity"/>:
    /// <c>create</c> on the schema <c>identity</c>, each table privilege other than <see cref="Commands"/>,
    /// <c>references</c> on a single column (one held on the whole table is that table's row alone), and
    /// each privilege on a sequence, that <c>saasbtp_identity</c> holds, one row each.
    /// </summary>
    private const string IdentityRoleExcessOnIdentitySql = """
        select 'create on schema ' || n.nspname
        from pg_namespace n
        where n.nspname = 'identity' and has_schema_privilege('saasbtp_identity', n.oid, 'create')
        union all
        select privilege || ' on ' || c.relname
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['truncate', 'references', 'trigger', 'maintain']) privilege
        where n.nspname = 'identity' and c.relkind in ('r', 'p', 'v', 'm', 'f')
          and has_table_privilege('saasbtp_identity', c.oid, privilege)
        union all
        select 'references on ' || c.relname || '.' || a.attname
        from pg_attribute a
        join pg_class c on c.oid = a.attrelid
        join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'identity' and c.relkind in ('r', 'p', 'v', 'm', 'f') and a.attnum > 0 and not a.attisdropped
          and case when c.relkind in ('r', 'p', 'v', 'm', 'f')
                   then has_column_privilege('saasbtp_identity', c.oid, a.attnum, 'references')
                        and not has_table_privilege('saasbtp_identity', c.oid, 'references')
                   else false end
        union all
        select privilege || ' on sequence ' || c.relname
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        cross join unnest(array['usage', 'select', 'update']) privilege
        where n.nspname = 'identity'
          and case when c.relkind = 'S' then has_sequence_privilege('saasbtp_identity', c.oid, privilege) else false end
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="NeitherRoleHoldsAnAttributeTheDecisionsExclude"/>: each of the five
    /// attributes the roles <c>@roles</c> hold, one row each. A role that does not exist is an error.
    /// </summary>
    private const string RoleAttributesSql = """
        select r.rolname || ': ' || a.attribute
        from unnest(@roles) role
        join pg_roles r on r.oid = role::regrole
        cross join lateral (values
            ('superuser', r.rolsuper), ('createdb', r.rolcreatedb), ('createrole', r.rolcreaterole),
            ('replication', r.rolreplication), ('bypassrls', r.rolbypassrls)) a(attribute, held)
        where a.held
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="NeitherRoleMayGrantWhatItHolds"/>: each privilege granted to one of the
    /// roles <c>@roles</c> with grant option, one row each, read from the access control lists of the
    /// current database and of every schema, relation, sequence, column and function in it.
    /// </summary>
    private const string GrantOptionsSql = """
        select role || ': ' || lower(a.privilege_type) || ' on ' || o.name
        from (
            select 'database ' || d.datname, d.datacl from pg_database d where d.datname = current_database()
            union all
            select 'schema ' || n.nspname, n.nspacl from pg_namespace n
            union all
            select case c.relkind when 'S' then 'sequence ' else '' end || n.nspname || '.' || c.relname, c.relacl
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            union all
            select n.nspname || '.' || c.relname || '.' || t.attname, t.attacl
            from pg_attribute t
            join pg_class c on c.oid = t.attrelid
            join pg_namespace n on n.oid = c.relnamespace
            union all
            select n.nspname || '.' || p.proname, p.proacl
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
        ) o(name, acl)
        cross join lateral aclexplode(o.acl) a
        join unnest(@roles) role on a.grantee = role::regrole
        where a.is_grantable
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="NeitherRoleOwnsAnObject"/>: each object one of the roles <c>@roles</c> owns, one row each,
    /// read from <c>pg_shdepend</c>, where PostgreSQL records the owner of every kind of object, in every database. An
    /// object of another database is named by its catalogue and identifier, which only that database can resolve.
    /// </summary>
    private const string OwnedSql = """
        select role || ': ' || coalesce(
            case when d.dbid = 0 or b.datname = current_database() then pg_describe_object(d.classid, d.objid, d.objsubid) end,
            d.classid::regclass || ' ' || d.objid || ' of database ' || coalesce(b.datname, d.dbid::text))
        from unnest(@roles) role
        join pg_shdepend d on d.refclassid = 'pg_authid'::regclass and d.refobjid = role::regrole and d.deptype = 'o'
        left join pg_database b on b.oid = d.dbid
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="NeitherRoleHoldsTemporaryOnTheDatabase"/>: each of the roles <c>@roles</c> that holds
    /// <c>temporary</c> on the current database, directly, through PUBLIC or through a role.
    /// </summary>
    private const string TemporarySql = """
        select role || ': temporary on database ' || current_database()
        from unnest(@roles) role
        where has_database_privilege(role, current_database(), 'temporary')
        order by 1
        """;

    /// <summary>
    /// The statement of <see cref="TheIdentityRoleUpdatesNoColumnOfAnAppendOnlyTable"/>: each column of the tables
    /// <c>@tables</c> of <c>identity</c> that <c>saasbtp_identity</c> may update, by a privilege on it or on its table.
    /// </summary>
    private const string UpdatableColumnsSql = """
        select c.relname || '.' || a.attname
        from pg_attribute a
        join pg_class c on c.oid = a.attrelid
        join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'identity' and c.relname = any(@tables) and a.attnum > 0 and not a.attisdropped
          and has_column_privilege('saasbtp_identity', c.oid, a.attnum, 'update')
        order by 1
        """;

    /// <summary>
    /// Every table of <c>identity</c>, enumerated from the catalogue, forces row level security, and
    /// <c>saasbtp_identity</c> reads and writes it (ADR-ARCH-027 §3, ADR-ARCH-053 decisions 1 and 3):
    /// for each of select, insert, update and delete, it holds the privilege and a permissive policy
    /// for that command admits it by role, reading no <c>app.user_id</c>. A table <see cref="AppendOnly"/>
    /// names, with its decision, is exempt from update, and from update only: a new table needs all
    /// four until a decision says otherwise.
    /// </summary>
    [Fact]
    public async Task EveryIdentityTableForcesRowLevelSecurityAndAdmitsTheIdentityRole()
    {
        var rows = await database.ReadAsSuperuserAsync("""
            select c.relname || ':' || c.relrowsecurity || ':' || c.relforcerowsecurity
                || (select string_agg(
                        ':' || command || '=' || has_table_privilege('saasbtp_identity', c.oid, command)
                            || '/' || exists (
                                select 1 from pg_policy p
                                where p.polrelid = c.oid and p.polpermissive
                                  and p.polcmd::text in ('*', case command when 'select' then 'r' when 'insert' then 'a'
                                                                           when 'update' then 'w' else 'd' end)
                                  and 'saasbtp_identity'::regrole::oid = any(p.polroles)
                                  and coalesce(pg_get_expr(p.polqual, p.polrelid), '') not like '%app.user_id%'
                                  and coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '') not like '%app.user_id%'),
                        '' order by ordinal)
                    from unnest(@commands::text[]) with ordinality u(command, ordinal))
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'identity' and c.relkind in ('r', 'p')
            order by c.relname
            """,
            ("commands", Commands));

        var tables = rows.Select(row => row.Split(':')[0]).ToList();
        Assert.Superset(StoreTables.ToHashSet(), tables.ToHashSet());
        Assert.All(AppendOnly.Keys, table => Assert.Contains(table, tables));

        var expected = tables.Select(table => table + ":true:true" + string.Concat(Commands.Select(command =>
            command == "update" && AppendOnly.ContainsKey(table) ? ":update=false/false" : $":{command}=true/true")));
        Assert.Equal(expected, rows);
    }

    /// <summary>
    /// No policy of <c>identity</c> reads <c>app.user_id</c> but the one of <c>saasbtp_api</c> on the
    /// authorizations, which admits that role alone (ADR-ARCH-053 decisions 3 and 5).
    /// </summary>
    [Fact]
    public async Task OnlyTheApiPolicyReadsTheSubject()
    {
        var rows = await database.ReadAsSuperuserAsync("""
            select c.relname || ':' || p.polname || ':' || p.polcmd::text || ':'
                || (select string_agg(r.rolname, ',' order by r.rolname) from pg_roles r where r.oid = any(p.polroles))
            from pg_policy p
            join pg_class c on c.oid = p.polrelid
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'identity'
              and (coalesce(pg_get_expr(p.polqual, p.polrelid), '') like '%app.user_id%'
                   or coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '') like '%app.user_id%')
            order by 1
            """);

        Assert.Equal(["authorizations:authorizations__api_select:r:saasbtp_api"], rows);
    }

    /// <summary>The store tables admit <c>saasbtp_identity</c> for every command, by privilege and by policy.</summary>
    [Fact]
    public async Task TheStoreTablesAdmitTheIdentityRoleForEveryCommand()
    {
        var rows = await database.ReadAsSuperuserAsync("""
            select c.relname || ':'
                || has_table_privilege('saasbtp_identity', c.oid, 'select') || ':'
                || has_table_privilege('saasbtp_identity', c.oid, 'insert') || ':'
                || has_table_privilege('saasbtp_identity', c.oid, 'update') || ':'
                || has_table_privilege('saasbtp_identity', c.oid, 'delete') || ':'
                || exists (
                    select 1 from pg_policy p
                    where p.polrelid = c.oid and p.polpermissive and p.polcmd = '*'
                      and 'saasbtp_identity'::regrole::oid = any(p.polroles)
                      and pg_get_expr(p.polqual, p.polrelid) = 'true'
                      and pg_get_expr(p.polwithcheck, p.polrelid) = 'true')
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'identity' and c.relname = any(@tables)
            order by c.relname
            """,
            ("tables", StoreTables));

        Assert.Equal(StoreTables.Order(StringComparer.Ordinal).Select(table => $"{table}:true:true:true:true:true"), rows);
    }

    /// <summary>
    /// <c>saasbtp_identity</c> holds nothing outside <c>identity</c> (ADR-ARCH-053 decision 1,
    /// Consequences): no usage nor create on any other schema, no create on the database, no privilege on
    /// their tables, columns, sequences or functions, and no membership in any role, but its one
    /// exception, ADR-ARCH-054 decision 1's: usage on <c>access</c>, the select of
    /// <c>access.profiles(user_id)</c> and the execution of <c>access.account_has_profile</c>. A column privilege is
    /// read one privilege at a time, so that the select of that column admits no other privilege on it; a
    /// table privilege likewise, PostgreSQL 17's <c>maintain</c> included, and a sequence privilege each under
    /// its own name. Access's own grant test (<c>AccountHasProfileTests</c>) checks that exception in full.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleHoldsNothingOutsideIdentity()
    {
        var schemas = await database.ReadAsSuperuserAsync(OtherSchemasSql);
        Assert.Superset(new HashSet<string> { "access", "dbup", "public" }, schemas.ToHashSet());

        var held = await database.ReadAsSuperuserAsync(HeldSql, ("role", "saasbtp_identity"), ("schemas", schemas.ToArray()));

        Assert.Equal(IdentityRoleHeldOutsideIdentity, held);

        var refusal = await Assert.ThrowsAsync<PostgresException>(() =>
            IdentityDatabase.ExecuteAsync(database.Identity, "select id from access.profiles"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
    }

    /// <summary>
    /// On <c>identity</c> itself, <c>saasbtp_identity</c> neither creates an object, the schema being
    /// DbUp's, nor holds on any of its tables a privilege other than <see cref="Commands"/>
    /// (ADR-ARCH-053 decisions 1 and 2): no <c>truncate</c>, which row level security does not filter, no
    /// <c>references</c>, <c>trigger</c> nor <c>maintain</c>, and no <c>references</c> on a single column
    /// either. Nor does it hold a privilege on a sequence: none of its tables needs one, an identity column
    /// drawing from its own on the table's insert privilege. A table that comes to need one, for a default
    /// that calls <c>nextval</c>, states it here with its reason.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleHoldsNoCreateNorOtherTablePrivilegeOnIdentity()
    {
        var held = await database.ReadAsSuperuserAsync(IdentityRoleExcessOnIdentitySql);

        Assert.Empty(held);
    }

    /// <summary>
    /// <c>anon</c>, <c>authenticated</c> and <c>service_role</c> hold nothing on <c>identity</c>
    /// (ADR-ARCH-028 §5, ADR-ARCH-053 decision 3): no usage, no privilege on a table (PostgreSQL 17's
    /// <c>maintain</c> included), a column, a sequence or a function of it, directly, through PUBLIC or
    /// through a role; and a read is refused.
    /// </summary>
    [Fact]
    public async Task SupabaseRolesReadNothingOfIdentity()
    {
        var held = await database.ReadAsSuperuserAsync(SupabaseRolesHeldSql, ("roles", IdentityDatabase.SupabaseRoles.ToArray()));

        Assert.Empty(held);

        foreach (var role in IdentityDatabase.SupabaseRoles)
        {
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => IdentityDatabase.ExecuteAsync(
                database.Superuser,
                $"begin; set local role {role}; select count(*) from identity.authorizations; commit;"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
        }
    }

    /// <summary>
    /// <c>saasbtp_api</c> reads the identifier, subject and status of the authorizations, and nothing
    /// else of <c>identity</c>: no other column, no write, no other table privilege (PostgreSQL 17's
    /// <c>maintain</c> included), no sequence, and on the schema itself its usage without create
    /// (ADR-ARCH-053 decision 5). Nor does it reach more another way: no create on the database, and no
    /// membership in any role, <c>saasbtp_identity</c> included, which would open the rest of
    /// <c>identity</c> to it (the same decision; ADR-ARCH-028 §1 for <c>postgres</c>,
    /// <c>saasbtp_migrator</c> and Supabase's roles). Its rows are tested by behaviour in
    /// <see cref="TheApiReadsOnlyItsOwnSubjectsAuthorizations"/>.
    /// </summary>
    [Fact]
    public async Task TheApiReadsOnlyThreeColumnsOfTheAuthorizations()
    {
        var held = await database.ReadAsSuperuserAsync(ApiHeldSql);

        Assert.Equal(ApiHeldOnIdentity, held);
    }

    /// <summary>
    /// <c>saasbtp_api</c> holds nothing on <c>dbup</c>, the journal's schema, nor on <c>public</c>
    /// (ADR-ARCH-028 §2 and §3): no usage nor create on either, and no privilege on a table, a column, a
    /// sequence or a function of them, directly, through PUBLIC or through a role.
    /// </summary>
    [Fact]
    public async Task TheApiHoldsNothingOnDbupNorPublic()
    {
        var schemas = await database.ReadAsSuperuserAsync(OtherSchemasSql);
        Assert.Superset(DbupAndPublic.ToHashSet(), schemas.ToHashSet());

        var held = await database.ReadAsSuperuserAsync(HeldSql, ("role", "saasbtp_api"), ("schemas", DbupAndPublic));

        Assert.Empty(held);
    }

    /// <summary>
    /// Neither <c>saasbtp_api</c> nor <c>saasbtp_identity</c> is <c>superuser</c>, <c>createdb</c>,
    /// <c>createrole</c>, <c>replication</c> or <c>bypassrls</c> (ADR-ARCH-028 §1, ADR-ARCH-053
    /// decision 1). An attribute is never inherited; one reached by <c>set role</c> needs a membership,
    /// which the guards of each role report.
    /// </summary>
    [Fact]
    public async Task NeitherRoleHoldsAnAttributeTheDecisionsExclude()
    {
        var held = await database.ReadAsSuperuserAsync(RoleAttributesSql, ("roles", RuntimeRoles));

        Assert.Empty(held);
    }

    /// <summary>
    /// Neither <c>saasbtp_api</c> nor <c>saasbtp_identity</c> may grant to another role what it was
    /// granted: each receives what it needs (ADR-ARCH-028 §2, ADR-ARCH-053 decisions 1 and 5), from the
    /// DbUp scripts alone. Only options granted on the database, a schema, a relation, a sequence, a column
    /// or a function are read, not those an owner holds without a grant. PostgreSQL grants no such option
    /// to PUBLIC, and one held through a role needs a membership, which the guards of each role report.
    /// </summary>
    [Fact]
    public async Task NeitherRoleMayGrantWhatItHolds()
    {
        var held = await database.ReadAsSuperuserAsync(GrantOptionsSql, ("roles", RuntimeRoles));

        Assert.Empty(held);
    }

    /// <summary>
    /// Neither <c>saasbtp_api</c> nor <c>saasbtp_identity</c> owns anything (ADR-ARCH-028 §1, ADR-ARCH-053 decision 1): an
    /// owner alters its object and grants on it, whatever it was granted.
    /// </summary>
    [Fact]
    public async Task NeitherRoleOwnsAnObject()
    {
        var owned = await database.ReadAsSuperuserAsync(OwnedSql, ("roles", RuntimeRoles));

        Assert.Empty(owned);
    }

    /// <summary>
    /// Neither <c>saasbtp_api</c> nor <c>saasbtp_identity</c> creates a temporary table: <c>roles.sql</c> revokes
    /// <c>temporary</c> on the database from PUBLIC and grants it back to neither (ADR-ARCH-028 §3).
    /// </summary>
    [Fact]
    public async Task NeitherRoleHoldsTemporaryOnTheDatabase()
    {
        var held = await database.ReadAsSuperuserAsync(TemporarySql, ("roles", RuntimeRoles));

        Assert.Empty(held);
    }

    /// <summary>
    /// <c>saasbtp_identity</c> updates no column of a table <see cref="AppendOnly"/> names:
    /// <see cref="EveryIdentityTableForcesRowLevelSecurityAndAdmitsTheIdentityRole"/> reads <c>update</c> on the whole table
    /// only, which a privilege on one column does not give.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleUpdatesNoColumnOfAnAppendOnlyTable()
    {
        var updatable = await database.ReadAsSuperuserAsync(UpdatableColumnsSql, ("tables", AppendOnly.Keys.ToArray()));

        Assert.Empty(updatable);
    }

    /// <summary>
    /// A <c>maintain</c> granted to <c>saasbtp_identity</c> on a table outside <c>identity</c> is
    /// reported by the statement of <see cref="TheIdentityRoleHoldsNothingOutsideIdentity"/>, which then
    /// fails (PostgreSQL 17's MAINTAIN privilege).
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardReportsMaintainOutsideIdentity()
    {
        var schemas = await database.ReadAsSuperuserAsync(OtherSchemasSql);

        var held = await ReadInRolledBackTransactionAsync(
            "grant maintain on access.profiles to saasbtp_identity",
            HeldSql,
            ("role", "saasbtp_identity"),
            ("schemas", schemas.ToArray()));

        Assert.Equal(
            ["execute on access.account_has_profile", "maintain on access.profiles", "select on access.profiles.user_id", "usage on schema access"],
            held);
    }

    /// <summary>
    /// Each privilege <c>saasbtp_identity</c> holds on a sequence outside <c>identity</c> is reported by
    /// the statement of <see cref="TheIdentityRoleHoldsNothingOutsideIdentity"/> as a row of its own,
    /// named by that privilege.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardNamesEachSequencePrivilege()
    {
        var schemas = await database.ReadAsSuperuserAsync(OtherSchemasSql);

        var held = await ReadInRolledBackTransactionAsync(
            """
            create sequence public.grant_tests_sequence;
            grant select, update on sequence public.grant_tests_sequence to saasbtp_identity;
            """,
            HeldSql,
            ("role", "saasbtp_identity"),
            ("schemas", schemas.ToArray()));

        Assert.Equal(
            [
                "execute on access.account_has_profile", "select on access.profiles.user_id",
                "select on sequence public.grant_tests_sequence", "update on sequence public.grant_tests_sequence",
                "usage on schema access",
            ],
            held);
    }

    /// <summary>
    /// A <c>create</c> granted to <c>saasbtp_identity</c> on the database, which lets it create a schema,
    /// is reported by the statement of <see cref="TheIdentityRoleHoldsNothingOutsideIdentity"/>, which
    /// then fails.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardReportsCreateOnTheDatabase()
    {
        var schemas = await database.ReadAsSuperuserAsync(OtherSchemasSql);

        var held = await ReadInRolledBackTransactionAsync(
            $"grant create on database {RolesDatabase.DatabaseName} to saasbtp_identity",
            HeldSql,
            ("role", "saasbtp_identity"),
            ("schemas", schemas.ToArray()));

        Assert.Equal([$"create on database {RolesDatabase.DatabaseName}", .. IdentityRoleHeldOutsideIdentity], held);
    }

    /// <summary>
    /// A <c>maintain</c> granted to Supabase's roles on a table of <c>identity</c> is reported by the
    /// statement of <see cref="SupabaseRolesReadNothingOfIdentity"/>, which then fails.
    /// </summary>
    [Fact]
    public async Task TheSupabaseRolesGuardReportsMaintainOnIdentity()
    {
        var held = await ReadInRolledBackTransactionAsync(
            "grant maintain on identity.accounts to " + string.Join(", ", IdentityDatabase.SupabaseRoles),
            SupabaseRolesHeldSql,
            ("roles", IdentityDatabase.SupabaseRoles.ToArray()));

        Assert.Equal(IdentityDatabase.SupabaseRoles.Select(role => $"{role}: maintain on accounts"), held);
    }

    /// <summary>
    /// A <c>maintain</c> granted to <c>saasbtp_api</c> on a table of <c>identity</c> is reported by the
    /// statement of <see cref="TheApiReadsOnlyThreeColumnsOfTheAuthorizations"/>, which then fails.
    /// </summary>
    [Fact]
    public async Task TheApiGuardReportsMaintainOnIdentity()
    {
        var held = await ReadInRolledBackTransactionAsync("grant maintain on identity.accounts to saasbtp_api", ApiHeldSql);

        Assert.Equal(["maintain on accounts", .. ApiHeldOnIdentity], held);
    }

    /// <summary>
    /// A <c>create</c> granted to <c>saasbtp_api</c> on the schema <c>identity</c> is reported by the
    /// statement of <see cref="TheApiReadsOnlyThreeColumnsOfTheAuthorizations"/>, which then fails.
    /// </summary>
    [Fact]
    public async Task TheApiGuardReportsCreateOnTheIdentitySchema()
    {
        var held = await ReadInRolledBackTransactionAsync("grant create on schema identity to saasbtp_api", ApiHeldSql);

        Assert.Equal(["create on schema identity", .. ApiHeldOnIdentity], held);
    }

    /// <summary>
    /// A <c>create</c> granted to <c>saasbtp_api</c> on the database, which lets it create a schema, is
    /// reported by the statement of <see cref="TheApiReadsOnlyThreeColumnsOfTheAuthorizations"/>, which
    /// then fails.
    /// </summary>
    [Fact]
    public async Task TheApiGuardReportsCreateOnTheDatabase()
    {
        var held = await ReadInRolledBackTransactionAsync(
            $"grant create on database {RolesDatabase.DatabaseName} to saasbtp_api", ApiHeldSql);

        Assert.Equal([$"create on database {RolesDatabase.DatabaseName}", .. ApiHeldOnIdentity], held);
    }

    /// <summary>
    /// A membership of <c>saasbtp_api</c> in <c>saasbtp_identity</c> that inherits nothing, but lets it
    /// <c>set role</c>, is reported by the statement of
    /// <see cref="TheApiReadsOnlyThreeColumnsOfTheAuthorizations"/>, which then fails. Its row is the only
    /// one added: the privilege functions report nothing of such a membership.
    /// </summary>
    [Fact]
    public async Task TheApiGuardReportsAMembershipWithoutInheritance()
    {
        var held = await ReadInRolledBackTransactionAsync(
            "grant saasbtp_identity to saasbtp_api with inherit false, set true", ApiHeldSql);

        Assert.Equal(["member of saasbtp_identity", .. ApiHeldOnIdentity], held);
    }

    /// <summary>
    /// A <c>create</c> granted to <c>saasbtp_identity</c> on the schema <c>identity</c> is reported by the
    /// statement of <see cref="TheIdentityRoleHoldsNoCreateNorOtherTablePrivilegeOnIdentity"/>, which then
    /// fails.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardReportsCreateOnTheIdentitySchema()
    {
        var held = await ReadInRolledBackTransactionAsync(
            "grant create on schema identity to saasbtp_identity", IdentityRoleExcessOnIdentitySql);

        Assert.Equal(["create on schema identity"], held);
    }

    /// <summary>
    /// Each of <c>truncate</c>, <c>references</c>, <c>trigger</c> and <c>maintain</c> granted to
    /// <c>saasbtp_identity</c> on a table of <c>identity</c> is reported by the statement of
    /// <see cref="TheIdentityRoleHoldsNoCreateNorOtherTablePrivilegeOnIdentity"/> as a row of its own, so
    /// that any one of them fails it.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardReportsEachOtherTablePrivilegeOnIdentity()
    {
        var held = await ReadInRolledBackTransactionAsync(
            "grant truncate, references, trigger, maintain on identity.accounts to saasbtp_identity",
            IdentityRoleExcessOnIdentitySql);

        Assert.Equal(
            ["maintain on accounts", "references on accounts", "trigger on accounts", "truncate on accounts"],
            held);
    }

    /// <summary>
    /// A <c>references</c> granted to <c>saasbtp_identity</c> on a single column of a table of
    /// <c>identity</c> is reported by the statement of
    /// <see cref="TheIdentityRoleHoldsNoCreateNorOtherTablePrivilegeOnIdentity"/>, which then fails.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardReportsReferencesOnAColumnOfIdentity()
    {
        var held = await ReadInRolledBackTransactionAsync(
            "grant references (id) on identity.accounts to saasbtp_identity", IdentityRoleExcessOnIdentitySql);

        Assert.Equal(["references on accounts.id"], held);
    }

    /// <summary>
    /// Each privilege granted to <c>saasbtp_identity</c> on a sequence of <c>identity</c> is reported by
    /// the statement of <see cref="TheIdentityRoleHoldsNoCreateNorOtherTablePrivilegeOnIdentity"/> as a row
    /// of its own, so that any one of them fails it.
    /// </summary>
    [Fact]
    public async Task TheIdentityRoleGuardReportsEachSequencePrivilegeOnIdentity()
    {
        var held = await ReadInRolledBackTransactionAsync(
            "grant usage, select, update on sequence identity.account_claims_id_seq to saasbtp_identity",
            IdentityRoleExcessOnIdentitySql);

        Assert.Equal(
            [
                "select on sequence account_claims_id_seq", "update on sequence account_claims_id_seq",
                "usage on sequence account_claims_id_seq",
            ],
            held);
    }

    /// <summary>
    /// What <c>saasbtp_api</c> is granted on <c>dbup</c>, and the <c>usage</c> of <c>public</c> given back
    /// to PUBLIC, are reported by the statement of <see cref="TheApiHoldsNothingOnDbupNorPublic"/>, which
    /// then fails.
    /// </summary>
    [Fact]
    public async Task TheApiGuardReportsWhatItHoldsOnDbupAndPublic()
    {
        var held = await ReadInRolledBackTransactionAsync(
            """
            grant usage on schema dbup to saasbtp_api;
            grant delete on dbup.schemaversions to saasbtp_api;
            grant usage on schema public to public;
            """,
            HeldSql,
            ("role", "saasbtp_api"),
            ("schemas", DbupAndPublic));

        Assert.Equal(["delete on dbup.schemaversions", "usage on schema dbup", "usage on schema public"], held);
    }

    /// <summary>
    /// Each of the five attributes, given to either role, is reported by the statement of
    /// <see cref="NeitherRoleHoldsAnAttributeTheDecisionsExclude"/> under its own name, and fails it.
    /// </summary>
    [Theory]
    [InlineData("superuser")]
    [InlineData("createdb")]
    [InlineData("createrole")]
    [InlineData("replication")]
    [InlineData("bypassrls")]
    public async Task TheAttributeGuardReportsEachAttribute(string attribute)
    {
        foreach (var role in RuntimeRoles)
        {
            var held = await ReadInRolledBackTransactionAsync(
                $"alter role {role} {attribute}", RoleAttributesSql, ("roles", RuntimeRoles));

            Assert.Equal([$"{role}: {attribute}"], held);
        }
    }

    /// <summary>
    /// A privilege granted with grant option to either role, on each kind of object, is reported by the
    /// statement of <see cref="NeitherRoleMayGrantWhatItHolds"/> as a row of its own, which fails it.
    /// </summary>
    [Fact]
    public async Task TheGrantOptionGuardReportsEachKindOfObject()
    {
        var held = await ReadInRolledBackTransactionAsync(
            $"""
            grant create on database {RolesDatabase.DatabaseName} to saasbtp_api with grant option;
            grant usage on schema identity to saasbtp_api with grant option;
            grant select (id) on identity.authorizations to saasbtp_api with grant option;
            grant execute on function identity.session_is_active(uuid) to saasbtp_api with grant option;
            grant select on identity.accounts to saasbtp_identity with grant option;
            grant usage on sequence identity.account_claims_id_seq to saasbtp_identity with grant option;
            """,
            GrantOptionsSql,
            ("roles", RuntimeRoles));

        Assert.Equal(
            [
                $"saasbtp_api: create on database {RolesDatabase.DatabaseName}",
                "saasbtp_api: execute on identity.session_is_active",
                "saasbtp_api: select on identity.authorizations.id",
                "saasbtp_api: usage on schema identity",
                "saasbtp_identity: select on identity.accounts",
                "saasbtp_identity: usage on sequence identity.account_claims_id_seq",
            ],
            held);
    }

    /// <summary>
    /// An object given to either role is reported by the statement of <see cref="NeitherRoleOwnsAnObject"/> as a row of its
    /// own, whatever its kind, the database included. The other objects are the transaction's own, so that no table another
    /// test uses is locked.
    /// </summary>
    [Fact]
    public async Task TheOwnershipGuardReportsEachKindOfObject()
    {
        var owned = await ReadInRolledBackTransactionAsync(
            $"""
            create schema grant_tests;
            create table grant_tests.owned (id uuid);
            create sequence grant_tests.owned_sequence;
            create function grant_tests.owned_function() returns integer language sql return 1;
            alter table grant_tests.owned owner to saasbtp_api;
            alter function grant_tests.owned_function() owner to saasbtp_api;
            alter sequence grant_tests.owned_sequence owner to saasbtp_identity;
            alter schema grant_tests owner to saasbtp_identity;
            alter database {RolesDatabase.DatabaseName} owner to saasbtp_identity;
            """,
            OwnedSql,
            ("roles", RuntimeRoles));

        Assert.Equal(
            new[]
            {
                "saasbtp_api: function grant_tests.owned_function()",
                "saasbtp_api: table grant_tests.owned",
                $"saasbtp_identity: database {RolesDatabase.DatabaseName}",
                "saasbtp_identity: schema grant_tests",
                "saasbtp_identity: sequence grant_tests.owned_sequence",
            },
            owned.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A <c>temporary</c> on the database granted to either role, or given back to PUBLIC, is reported by the statement of
    /// <see cref="NeitherRoleHoldsTemporaryOnTheDatabase"/>, which then fails.
    /// </summary>
    [Theory]
    [InlineData("saasbtp_api", new[] { "saasbtp_api" })]
    [InlineData("saasbtp_identity", new[] { "saasbtp_identity" })]
    [InlineData("public", new[] { "saasbtp_api", "saasbtp_identity" })]
    public async Task TheTemporaryGuardReportsEachGrant(string grantee, string[] holders)
    {
        var held = await ReadInRolledBackTransactionAsync(
            $"grant temporary on database {RolesDatabase.DatabaseName} to {grantee}", TemporarySql, ("roles", RuntimeRoles));

        Assert.Equal(holders.Select(role => $"{role}: temporary on database {RolesDatabase.DatabaseName}"), held);
    }

    /// <summary>
    /// An <c>update</c> granted to <c>saasbtp_identity</c> on a single column of a table <see cref="AppendOnly"/> names is
    /// reported by the statement of <see cref="TheIdentityRoleUpdatesNoColumnOfAnAppendOnlyTable"/>, which then fails.
    /// </summary>
    [Fact]
    public async Task TheAppendOnlyGuardReportsUpdateOnOneColumn()
    {
        foreach (var table in AppendOnly.Keys)
        {
            var updatable = await ReadInRolledBackTransactionAsync(
                $"grant update (id) on identity.{table} to saasbtp_identity", UpdatableColumnsSql, ("tables", AppendOnly.Keys.ToArray()));

            Assert.Equal([$"{table}.id"], updatable);
        }
    }

    /// <summary>
    /// As <c>saasbtp_api</c>, with its subject set first, the three columns of the authorizations read
    /// that subject's rows only; another column, and another table, are refused (ADR-ARCH-053 decision 5).
    /// </summary>
    [Fact]
    public async Task TheApiReadsOnlyItsOwnSubjectsAuthorizations()
    {
        var subject = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var own = await Authorizations.InsertAsync(database, subject, "valid");
        var revoked = await Authorizations.InsertAsync(database, subject, "revoked");
        await Authorizations.InsertAsync(database, other, "valid");

        var read = await Authorizations.ReadAsApiAsync(database, subject, "select id from identity.authorizations");

        Assert.Equal(new[] { own, revoked }.Order(), read.Order());
        Assert.Empty(await Authorizations.ReadAsApiAsync(database, subject: null, "select id from identity.authorizations"));

        foreach (var sql in new[]
        {
            "select concurrency_token from identity.authorizations",
            "select id from identity.tokens",
            "select id from identity.accounts",
        })
        {
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => Authorizations.ReadAsApiAsync(database, subject, sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
        }

        // A write, in a transaction that is not read-only, so that only the privilege refuses it.
        var write = await Assert.ThrowsAsync<PostgresException>(() => IdentityDatabase.ExecuteAsync(
            database.Api,
            "begin; select set_config('app.user_id', @sub, true); update identity.authorizations set status = 'valid' where id = @id; commit;",
            ("sub", subject.ToString()),
            ("id", revoked)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, write.SqlState);
    }

    /// <summary>
    /// <c>saasbtp_api</c> executes <c>identity.session_is_active</c> and no other function of
    /// <c>identity</c>; PUBLIC executes none (ADR-ARCH-053 decision 5).
    /// </summary>
    [Fact]
    public async Task TheApiExecutesOnlyTheSessionFunction()
    {
        var rows = await database.ReadAsSuperuserAsync("""
            select p.proname || ':' || has_function_privilege('saasbtp_api', p.oid, 'execute') || ':'
                || exists (select 1 from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                           where a.grantee = 0 and a.privilege_type = 'EXECUTE')
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'identity'
            order by p.proname
            """);

        Assert.Contains("session_is_active:true:false", rows);
        Assert.All(rows.Where(row => !row.StartsWith("session_is_active:", StringComparison.Ordinal)),
            row => Assert.EndsWith(":false:false", row, StringComparison.Ordinal));
    }

    /// <summary>No function of <c>identity</c> runs as <c>security definer</c> (ADR-ARCH-053 decision 3).</summary>
    [Fact]
    public async Task NoFunctionOfIdentityIsSecurityDefiner()
    {
        var rows = await database.ReadAsSuperuserAsync("""
            select p.proname || ':' || p.prosecdef
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'identity'
            order by p.proname
            """);

        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.EndsWith(":false", row, StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs <paramref name="setup"/>, then reads the first column of every row of <paramref name="sql"/>
    /// as text, as the container's superuser, in one transaction rolled back at the end: the setup is
    /// never committed, so no other test sees it.
    /// </summary>
    private async Task<List<string>> ReadInRolledBackTransactionAsync(
        string setup, string sql, params (string Name, object? Value)[] parameters)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var command = new NpgsqlCommand(setup, connection, transaction))
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var rows = new List<string>();
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(reader.GetString(0));
            }
        }

        await transaction.RollbackAsync(cancellationToken);
        return rows;
    }
}
