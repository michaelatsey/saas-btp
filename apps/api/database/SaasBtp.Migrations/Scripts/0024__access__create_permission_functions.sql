-- What Access publishes beside access.may_act_in: the question of a permission (ADR-ARCH-095 section 5) and the lock on a
-- person's rights (ADR-ARCH-096 decision 1). A module calls them through functions of its own schema (ADR-ARCH-033
-- decisions 1 and 2). Script 0002 closed the default that lets PUBLIC execute a new function.

-- True when the subject of the current transaction may do this act in this workspace: they have a current access to it, and
-- hold a role that allows the act at the level of a workspace. One role is found for now, Owner, held through the current
-- ownership of the workspace's organization (INV-ACCESS-12); what it allows is read from its rows. Never null: false
-- without a subject, for an unknown token and for a token asked at another level.
--
-- No policy of a table read here may call this function: it would call itself.
create function access.may_in_workspace(permission text, workspace_id uuid)
returns boolean
language sql
stable
security invoker
set search_path = ''
as $$
  select access.may_act_in(may_in_workspace.workspace_id)
    and exists (
      select 1
      from access.workspaces w
      join access.organizations g on g.id = w.organization_id
      join access.ownerships o on o.id = g.current_ownership_id and o.organization_id = g.id
      join access.roles r on r.organization_id is null and r.token = 'owner'
      join access.role_permissions a on a.role_id = r.id
      where w.id = may_in_workspace.workspace_id
        and o.profile_id = (select access.current_profile_id())
        and a.permission = may_in_workspace.permission
        and a.level = 'workspace'
    )
$$;

-- The key of the lock on one person's rights, in class 95: the last 4 bytes of their profile's identifier, as an integer.
-- This is its one definition.
create function access.rights_key(profile_id uuid)
returns integer
language sql
immutable
security invoker
set search_path = ''
as $$
  select ('x' || right(rights_key.profile_id::text, 8))::bit(32)::integer
$$;

-- Takes, shared and until the transaction ends, the lock on what the offered roles allow, (96, 0), then the lock on the
-- caller's rights, (95, key), and says whether the caller has a profile. An act calls it in a statement of its own, before
-- it asks for a permission: in one statement with the question, the answer would come from before the wait. A withdrawal
-- never calls it (ADR-ARCH-096 decision 1). The profile is read once: the answer is true only when its key is held.
create function access.hold_rights()
returns boolean
language plpgsql
volatile
security invoker
set search_path = ''
as $$
declare
  profile uuid;
begin
  perform pg_advisory_xact_lock_shared(96, 0);

  profile := access.current_profile_id();
  if profile is null then
    return false;
  end if;

  perform pg_advisory_xact_lock_shared(95, access.rights_key(profile));
  return true;
end
$$;

grant execute on function access.may_in_workspace(text, uuid) to saasbtp_api;
grant execute on function access.rights_key(uuid) to saasbtp_api;
grant execute on function access.hold_rights() to saasbtp_api;
