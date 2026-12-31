-- The roles the product offers and what each allows (ADR-ARCH-095 sections 1 to 3; contract.md BP-006 §5), and their rows.
--
-- Read by access.may_in_workspace (0024) and written by scripts alone. Neither table maps an aggregate, so neither carries
-- an audit column nor a version (sql.md, Audit / lifecycle).

create table access.roles (
  id uuid not null,
  -- Null for an offered role. It keeps the place of the roles a company will make for itself (ADR-ARCH-095 section 3).
  -- It has no foreign key yet: the script that brings those roles replaces ck_roles__offered by one. Creating the key here
  -- would lock access.organizations against every founding under way, to check a column that is always null.
  organization_id uuid,
  -- The longest token, authorized_works_manager, is 24 characters.
  token varchar(24) not null,
  constraint pk_roles primary key (id),
  -- Two nulls are equal here: an offered role exists once.
  constraint ux_roles__organization_id_token unique nulls not distinct (organization_id, token),
  constraint ck_roles__offered check (organization_id is null),
  constraint ck_roles__token check (token in ('owner', 'administrator', 'authorized_works_manager', 'collaborator'))
);

create table access.role_permissions (
  id uuid not null,
  role_id uuid not null,
  permission varchar(50) not null,
  -- What the permission is asked of: workspace or organization, 12 characters at most.
  level varchar(12) not null,
  constraint pk_role_permissions primary key (id),
  constraint fk_role_permissions__roles foreign key (role_id) references access.roles (id),
  constraint ux_role_permissions__role_id_permission unique (role_id, permission),
  -- The closed set of the domain (PermissionList): each token with the one level it is asked at.
  constraint ck_role_permissions__permission_level check ((permission, level) in (('create_site', 'workspace')))
);

alter table access.roles enable row level security;
alter table access.roles force row level security;
alter table access.role_permissions enable row level security;
alter table access.role_permissions force row level security;

-- Any subject reads the offered roles, a person without a profile included; no API role writes them.
grant select on access.roles, access.role_permissions to saasbtp_api;

create policy roles__select on access.roles
  for select to saasbtp_api
  using (
    roles.organization_id is null
    and (select nullif(current_setting('app.user_id', true), '')::uuid) is not null
  );

create policy role_permissions__select on access.role_permissions
  for select to saasbtp_api
  using (exists (
    select 1
    from access.roles r
    where r.id = role_permissions.role_id
      and r.organization_id is null
  ));

-- The scripts that write the offered roles run as saasbtp_migrator, which forced row level security holds to the policies
-- too (sql.md, RLS). These admit the offered roles and no other.
create policy roles__migrator on access.roles
  for all to saasbtp_migrator
  using (roles.organization_id is null)
  with check (roles.organization_id is null);

create policy role_permissions__migrator on access.role_permissions
  for all to saasbtp_migrator
  using (exists (
    select 1 from access.roles r where r.id = role_permissions.role_id and r.organization_id is null
  ))
  with check (exists (
    select 1 from access.roles r where r.id = role_permissions.role_id and r.organization_id is null
  ));

-- The offered roles, and create_site for each that allows it: every one but Collaborator (ADR-ARCH-095 section 2).
do $$
declare
  written bigint;
begin
  insert into access.roles (id, token) values
    ('01a2c965-7800-7fc6-9131-150a44440915', 'owner'),
    ('01a2c965-7801-788d-baa1-9c2c649097ae', 'administrator'),
    ('01a2c965-7802-7c51-a93a-3cfe5ed74cb6', 'authorized_works_manager'),
    ('01a2c965-7803-73ce-a9da-91ed1ea5b103', 'collaborator');
  get diagnostics written = row_count;
  if written <> 4 then
    raise exception 'the offered roles: % rows written, 4 expected', written;
  end if;

  insert into access.role_permissions (id, role_id, permission, level) values
    ('01a2c965-7804-795f-afc3-aa7924947945', '01a2c965-7800-7fc6-9131-150a44440915', 'create_site', 'workspace'),
    ('01a2c965-7805-72f7-ac9f-9c1d00fff057', '01a2c965-7801-788d-baa1-9c2c649097ae', 'create_site', 'workspace'),
    ('01a2c965-7806-74e7-926b-a183f91ff84d', '01a2c965-7802-7c51-a93a-3cfe5ed74cb6', 'create_site', 'workspace');
  get diagnostics written = row_count;
  if written <> 3 then
    raise exception 'what the offered roles allow: % rows written, 3 expected', written;
  end if;
end
$$;
