namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// What the catalogue of the migrated database holds for the <c>site</c> schema: the policies of contract.md
/// BP-006 §5, and its functions (ADR-ARCH-095 sections 5 and 7).
/// </summary>
public sealed class CatalogTests(SiteDatabase database)
{
    /// <summary>
    /// Row level security enabled and forced, permissive policies for insert and select and no other, no restrictive
    /// one, and the same two commands granted.
    /// </summary>
    [Fact]
    public async Task PoliciesCoverEveryCommandTheApiUses()
    {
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
                || ':' || (select string_agg(a.grantee::regrole || '=' || lower(a.privilege_type), ',' order by a.privilege_type)
                           from aclexplode(c.relacl) a where a.grantee <> c.relowner)
            from pg_class c
            where c.relnamespace = 'site'::regnamespace and c.relkind in ('r', 'p')
            order by c.relname
            """;
        const string rest = ":true:true:insert,select::saasbtp_api=insert,saasbtp_api=select";

        Assert.Equal(["creation_receipts" + rest, "creation_scopes" + rest, "sites" + rest], await database.ReadAsync(sql));
    }

    [Fact]
    public async Task Design608_V12_TheFunctionsRunAsTheirCallerAndAreGrantedToTheApiOnly()
    {
        const string sql = """
            select p.proname || '(' || pg_get_function_identity_arguments(p.oid) || '):' || p.prorettype::regtype
                || ':definer=' || p.prosecdef || ':' || p.provolatile::text || ':' || array_to_string(p.proconfig, ',') || ':'
                || (select string_agg(case a.grantee when 0 then 'PUBLIC' else a.grantee::regrole::text end, ',')
                    from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                    where a.privilege_type = 'EXECUTE' and a.grantee <> p.proowner)
            from pg_proc p
            where p.pronamespace = 'site'::regnamespace
            order by p.proname
            """;

        Assert.Equal(
            [
                "hold_rights():boolean:definer=false:v:search_path=\"\":saasbtp_api",
                "may_act_in(workspace_id uuid):boolean:definer=false:s:search_path=\"\":saasbtp_api",
                "may_in_workspace(permission text, workspace_id uuid):boolean:definer=false:s:search_path=\"\":saasbtp_api",
                "may_read_site(workspace_id uuid, site_id uuid):boolean:definer=false:s:search_path=\"\":saasbtp_api",
            ],
            await database.ReadAsync(sql));
    }

    /// <summary>
    /// The policies call functions of <c>site</c> only. Each of those functions is one call to a function of Access, and
    /// neither they nor any function of Access name a table or a function of <c>site</c>: no policy can call itself.
    /// </summary>
    [Fact]
    public async Task Design608_V12_NoPolicyCallsItself()
    {
        const string called = """
            select distinct p.polname || ':' || f.pronamespace::regnamespace || '.' || f.proname
            from pg_policy p
            join pg_class c on c.oid = p.polrelid
            join pg_depend d on d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_proc'::regclass
            join pg_proc f on f.oid = d.refobjid
            where c.relnamespace = 'site'::regnamespace and f.pronamespace <> 'pg_catalog'::regnamespace
            order by 1
            """;
        const string bodies = """
            select p.proname || ':' || trim(regexp_replace(p.prosrc, '\s+', ' ', 'g'))
            from pg_proc p where p.pronamespace = 'site'::regnamespace order by p.proname
            """;
        const string back = """
            select p.proname::text from pg_proc p
            where p.pronamespace = 'access'::regnamespace and p.prosrc ~ '\msite\.'
            """;

        Assert.Equal(
            [
                "creation_scopes__insert:site.may_in_workspace",
                "creation_scopes__select:site.may_act_in",
                "sites__insert:site.may_in_workspace",
                "sites__select:site.may_read_site",
            ],
            await database.ReadAsync(called));
        Assert.Equal(
            [
                "hold_rights:select access.hold_rights()",
                "may_act_in:select access.may_act_in(may_act_in.workspace_id)",
                "may_in_workspace:select access.may_in_workspace(may_in_workspace.permission, may_in_workspace.workspace_id)",
                "may_read_site:select access.may_act_in(may_read_site.workspace_id)",
            ],
            await database.ReadAsync(bodies));
        Assert.Empty(await database.ReadAsync(back));
    }
}
