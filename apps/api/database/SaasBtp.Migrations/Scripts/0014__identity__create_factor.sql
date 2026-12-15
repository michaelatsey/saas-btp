-- The stronger factor (contract.md §2, "Stronger factor"; §3.2, "Register the factor"; ADR-ARCH-048 decision 1;
-- #278): an account's set of ten one-time codes, each of 12 digits, stored only as the salted hash Identity's
-- password hasher made of it (ADR-ARCH-042 decision 2), never in plain text (contract.md §6).
--
-- identity.factors: the factor of one account, at most one (the unique index on account_id: a second
-- registration is answered 409). registered_at is when it was registered, its business fact; the account's own
-- audit columns record the change of its means. The failure counts contract.md §2 lists with the factor are
-- the factor proof's (ADR-ARCH-047 decision 3) and come with it (#279).
--
-- identity.factor_codes: the factor's codes. hash is Identity's version 3 format, 61 bytes in base 64, as
-- identity.code_challenges.live_hash; used_at is when a proof used the code, null while it is still accepted
-- (each code is accepted once, ADR-ARCH-048 decision 1).
--
-- Both are deleted with their account, as every other child table of identity.accounts, and the codes with
-- their factor; nothing in BP-002 deletes an account. No audit column: neither table maps an aggregate root
-- (sql.md "Audit / lifecycle"; contract.md §2 lists none).
--
-- Lock order (ADR-ARCH-057 decision 5): both are rows that belong to an account, in class (e) after the
-- account's row, and written only by a unit of work that holds that row for update, which serializes them.
create table identity.factors (
  id uuid not null,                       -- the factor's UUIDv7
  account_id uuid not null,               -- the account it belongs to
  registered_at timestamptz not null,     -- when it was registered
  constraint pk_factors primary key (id),
  constraint fk_factors__accounts foreign key (account_id) references identity.accounts (id) on delete cascade
);

-- One factor an account, and the factor's lookup by its account.
create unique index ux_factors__account_id on identity.factors (account_id);

create table identity.factor_codes (
  id uuid not null,                       -- the code's UUIDv7
  factor_id uuid not null,                -- the factor it belongs to
  hash varchar(84) not null,              -- Identity's V3 hash of the code: never the code
  used_at timestamptz null,               -- when a proof used it; null while it is accepted
  constraint pk_factor_codes primary key (id),
  constraint fk_factor_codes__factors foreign key (factor_id) references identity.factors (id) on delete cascade
);

-- The codes of a factor.
create index ix_factor_codes__factor_id on identity.factor_codes (factor_id);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the tables,
-- admitted by role (ADR-ARCH-053 decision 3), with the four privileges every identity table grants it
-- (GrantTests). Nothing is granted to PUBLIC, saasbtp_api, anon, authenticated or service_role.
alter table identity.factors enable row level security;
alter table identity.factors force row level security;
alter table identity.factor_codes enable row level security;
alter table identity.factor_codes force row level security;

grant select, insert, update, delete on identity.factors to saasbtp_identity;
grant select, insert, update, delete on identity.factor_codes to saasbtp_identity;

create policy factors__identity on identity.factors
  for all to saasbtp_identity using (true) with check (true);
create policy factor_codes__identity on identity.factor_codes
  for all to saasbtp_identity using (true) with check (true);
