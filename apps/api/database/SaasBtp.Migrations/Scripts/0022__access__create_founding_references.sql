-- The founding references (contract.md BP-001 §1, §5; ADR-ARCH-090 point 2): the references given to each account, by
-- rank, so that one founding is outstanding at a time (BP001-R8). A row holds no name and no state: whether a reference
-- is used is read from the organization under it. A row is never changed nor removed: insert and select only.
--
-- The table maps an aggregate root, auditable (sql.md, Audit / lifecycle), and has no column default: the API sets every
-- value before the write. The account is known by the identity provider's identifier, with no key to access.profiles:
-- the person may have no profile before their first founding.
create table access.founding_references (
  -- The reference: the identifier of the organization to found.
  id uuid not null,
  -- The identity provider's identifier of the account it was given to (ADR-ARCH-031 §2).
  user_id uuid not null,
  -- Its place among that account's references, from 1.
  rank integer not null,
  created_at timestamptz not null,
  created_by varchar(200) not null,
  updated_at timestamptz,
  updated_by varchar(200),
  aggregate_version bigint not null,
  -- One reference is given once, across every account and rank.
  constraint pk_founding_references primary key (id),
  -- Two calls that record one rank for one account meet here (contract.md §4).
  constraint ux_founding_references__user_id_rank unique (user_id, rank),
  constraint ck_founding_references__rank check (rank >= 1)
);

alter table access.founding_references enable row level security;
alter table access.founding_references force row level security;

grant select, insert on access.founding_references to saasbtp_api;

-- The subject's own rows, read from the setting directly, as the profiles' policies do (0003): the subject may have no
-- profile. That a next rank is recorded only as contract.md §2 says is the domain's rule, not a policy's.
create policy founding_references__insert on access.founding_references
  for insert to saasbtp_api
  with check (founding_references.user_id = (select nullif(current_setting('app.user_id', true), '')::uuid));

create policy founding_references__select on access.founding_references
  for select to saasbtp_api
  using (founding_references.user_id = (select nullif(current_setting('app.user_id', true), '')::uuid));
