-- The sites and the two records of each creation (contract.md BP-006 §1, §3, §5), with row level security enabled and
-- forced (ADR-ARCH-027 §3) and what saasbtp_api needs (ADR-ARCH-028 §2). No row is changed nor removed: insert and
-- select only.
--
-- A creation writes three rows in one transaction: the receipt, the scope, the site. Each is refused at commit without
-- the two others, on every column they share: the receipt and the scope are each tied to the site, both ways, and so to
-- one another. No column has a default: the API sets every value before the write.

create schema if not exists site;

grant usage on schema site to saasbtp_api;

-- What this module asks of Access, through functions of its own (ADR-ARCH-033 decisions 1 and 2, ADR-ARCH-095 section
-- 5): the only ones to replace when it moves out. Script 0002 closed the default that lets PUBLIC execute a new function.

-- True when the subject takes part in this workspace now.
create function site.may_act_in(workspace_id uuid)
returns boolean
language sql
stable
security invoker
set search_path = ''
as $$
  select access.may_act_in(may_act_in.workspace_id)
$$;

-- True when the subject may do this act in this workspace.
create function site.may_in_workspace(permission text, workspace_id uuid)
returns boolean
language sql
stable
security invoker
set search_path = ''
as $$
  select access.may_in_workspace(may_in_workspace.permission, may_in_workspace.workspace_id)
$$;

-- True when the subject may read this site: the one place where that is decided (INV-ACCESS-18). Until #609 gives its
-- rule, whoever takes part in the workspace reads its sites. It never reads site.sites: the policy that calls it would
-- call itself.
create function site.may_read_site(workspace_id uuid, site_id uuid)
returns boolean
language sql
stable
security invoker
set search_path = ''
as $$
  select access.may_act_in(may_read_site.workspace_id)
$$;

-- Takes the lock on the subject's rights, in a statement of its own before the permission is asked (ADR-ARCH-096
-- decision 1), and says whether the subject has a profile.
create function site.hold_rights()
returns boolean
language sql
volatile
security invoker
set search_path = ''
as $$
  select access.hold_rights()
$$;

grant execute on function site.may_act_in(uuid) to saasbtp_api;
grant execute on function site.may_in_workspace(text, uuid) to saasbtp_api;
grant execute on function site.may_read_site(uuid, uuid) to saasbtp_api;
grant execute on function site.hold_rights() to saasbtp_api;

-- A site (docs/domain/site.md), an aggregate root, auditable (sql.md, Audit / lifecycle).
create table site.sites (
  -- The reference of the creation, which the client generated.
  id uuid not null,
  -- The identifier of an Access workspace, with no key across schemas (ADR-ARCH-033 decision 1).
  workspace_id uuid not null,
  -- At most 200 Unicode scalar values (BP006-R4), which varchar counts.
  name varchar(200) not null,
  -- The longest token is 11 characters; #615 adds the other states.
  state varchar(11) not null,
  created_at timestamptz not null,
  -- An Actor: the canonical text of the identity provider's identifier of the person (ADR-ARCH-031 §2).
  created_by varchar(200) not null,
  updated_at timestamptz,
  updated_by varchar(200),
  aggregate_version bigint not null,
  constraint pk_sites primary key (id),
  -- The targets of the keys of the receipt and of the scope. The second starts with the workspace, so that it also
  -- serves the reads of one workspace.
  constraint ux_sites__id_created_by unique (id, created_by),
  constraint ux_sites__workspace_id_id_created_by unique (workspace_id, id, created_by),
  constraint ck_sites__state check (state in ('in_progress'))
);

-- That this person used this reference, and nothing of a workspace: they read it whatever became of their access.
create table site.creation_receipts (
  site_id uuid not null,
  created_by varchar(200) not null,
  constraint pk_creation_receipts primary key (site_id),
  constraint ux_creation_receipts__site_id_created_by unique (site_id, created_by),
  constraint fk_creation_receipts__sites foreign key (site_id, created_by) references site.sites (id, created_by)
    deferrable initially deferred
);

-- The workspace in which this person used this reference: they read it while they take part in it.
create table site.creation_scopes (
  site_id uuid not null,
  created_by varchar(200) not null,
  workspace_id uuid not null,
  constraint pk_creation_scopes primary key (site_id),
  constraint ux_creation_scopes__site_id_workspace_id_created_by unique (site_id, workspace_id, created_by),
  constraint fk_creation_scopes__sites foreign key (workspace_id, site_id, created_by)
    references site.sites (workspace_id, id, created_by)
    deferrable initially deferred
);

alter table site.sites
  add constraint fk_sites__creation_receipts foreign key (id, created_by)
    references site.creation_receipts (site_id, created_by)
    deferrable initially deferred,
  add constraint fk_sites__creation_scopes foreign key (id, workspace_id, created_by)
    references site.creation_scopes (site_id, workspace_id, created_by)
    deferrable initially deferred;

alter table site.sites enable row level security;
alter table site.sites force row level security;
alter table site.creation_receipts enable row level security;
alter table site.creation_receipts force row level security;
alter table site.creation_scopes enable row level security;
alter table site.creation_scopes force row level security;

grant select, insert on site.sites, site.creation_receipts, site.creation_scopes to saasbtp_api;

-- The policies of contract.md §5. The subject is read as a uuid, then as its canonical text, the only form created_by
-- holds; without a subject it is null, and no row is admitted.

create policy sites__insert on site.sites
  for insert to saasbtp_api
  with check (
    sites.created_by = (select nullif(current_setting('app.user_id', true), '')::uuid::text)
    and site.may_in_workspace('create_site', sites.workspace_id)
  );

create policy sites__select on site.sites
  for select to saasbtp_api
  using (site.may_read_site(sites.workspace_id, sites.id));

create policy creation_receipts__insert on site.creation_receipts
  for insert to saasbtp_api
  with check (creation_receipts.created_by = (select nullif(current_setting('app.user_id', true), '')::uuid::text));

create policy creation_receipts__select on site.creation_receipts
  for select to saasbtp_api
  using (creation_receipts.created_by = (select nullif(current_setting('app.user_id', true), '')::uuid::text));

create policy creation_scopes__insert on site.creation_scopes
  for insert to saasbtp_api
  with check (
    creation_scopes.created_by = (select nullif(current_setting('app.user_id', true), '')::uuid::text)
    and site.may_in_workspace('create_site', creation_scopes.workspace_id)
  );

create policy creation_scopes__select on site.creation_scopes
  for select to saasbtp_api
  using (
    creation_scopes.created_by = (select nullif(current_setting('app.user_id', true), '')::uuid::text)
    and site.may_act_in(creation_scopes.workspace_id)
  );
