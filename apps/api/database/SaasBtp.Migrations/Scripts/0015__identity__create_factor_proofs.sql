-- The factor proofs and the failed proofs of the stronger factor (contract.md §2, "Stronger factor" and "Factor
-- proof"; §3.2, "Prove the factor"; ADR-ARCH-047 decision 3; ADR-ARCH-048 decision 6; #279).
--
-- identity.factor_proofs: the grant a correct code of the factor creates, bound to the session that proved it
-- (session_id, the OpenIddict authorization of the token's sid), to the operation it names and to that operation's
-- target, the normalized value of a contact or null; it serves until expires_at, 5 minutes after proved_at, and once:
-- used_at is when the operation it served ran. session_id has no foreign key to identity.authorizations: OpenIddict's
-- prune deletes authorizations, class (g) of ADR-ARCH-057 decision 5, and a cascade from there would write rows of
-- class (e) after it.
--
-- identity.factor_failures: one row a failed proof, of the session that made it and of the contact that session was
-- signed in with (contact, its normalized value, the authorization's "contact" property). A session's rows retire
-- its attempts at the 5th; contact_locked_until is set on the failure that brings that contact's failures within 24
-- hours to 10, the end of the 24 hours its sessions are refused. The account-wide tier is ASP.NET Core Identity's
-- lockout, on identity.accounts' own columns (0005): access_failed_count and lockout_end.
--
-- Both are deleted with their account. Neither is pruned yet: a proof uses one of the factor's ten codes, and the
-- failures are bounded by the locks themselves; a failure older than a session's 30 days no longer counts. No audit
-- column: neither table maps an aggregate root (sql.md "Audit / lifecycle"; contract.md §2 lists none).
--
-- Lock order (ADR-ARCH-057 decision 5): rows that belong to an account, class (e) after the account's row, and
-- written only by a unit of work that holds that row for update, which serializes them.
create table identity.factor_proofs (
  id uuid not null,                         -- the proof's UUIDv7
  account_id uuid not null,                 -- the account whose factor was proved
  session_id uuid not null,                 -- the session that proved it
  operation varchar(32) not null,           -- the operation it serves, as contract.md §3.2 names it
  target varchar(256) null,                 -- the normalized value of the operation's contact; null when it has none
  proved_at timestamptz not null,           -- when the factor was proved
  used_at timestamptz null,                 -- when the operation it served ran; null while unused
  constraint pk_factor_proofs primary key (id),
  constraint fk_factor_proofs__accounts foreign key (account_id) references identity.accounts (id) on delete cascade,
  constraint ck_factor_proofs__operation check (operation in
    ('addContact', 'removeContact', 'changeContact', 'replaceFactor', 'removeFactor', 'requestRecovery'))
);

-- The proofs of a session of an account.
create index ix_factor_proofs__account_id_session_id on identity.factor_proofs (account_id, session_id);

create table identity.factor_failures (
  id uuid not null,                         -- the failure's UUIDv7
  account_id uuid not null,                 -- the account whose factor failed to be proved
  session_id uuid not null,                 -- the session that made the attempt
  contact varchar(256) not null,            -- the normalized value of the contact that session was signed in with
  failed_at timestamptz not null,           -- when
  contact_locked_until timestamptz null,    -- the end of the contact's lock this failure started; null when none
  constraint pk_factor_failures primary key (id),
  constraint fk_factor_failures__accounts foreign key (account_id) references identity.accounts (id) on delete cascade
);

-- A session's failures; a contact's failures within 24 hours and its latest lock.
create index ix_factor_failures__account_id_session_id on identity.factor_failures (account_id, session_id);
create index ix_factor_failures__account_id_contact_failed_at on identity.factor_failures (account_id, contact, failed_at);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the tables,
-- admitted by role (ADR-ARCH-053 decision 3), with the four privileges every identity table grants it
-- (GrantTests). Nothing is granted to PUBLIC, saasbtp_api, anon, authenticated or service_role.
alter table identity.factor_proofs enable row level security;
alter table identity.factor_proofs force row level security;
alter table identity.factor_failures enable row level security;
alter table identity.factor_failures force row level security;

grant select, insert, update, delete on identity.factor_proofs to saasbtp_identity;
grant select, insert, update, delete on identity.factor_failures to saasbtp_identity;

create policy factor_proofs__identity on identity.factor_proofs
  for all to saasbtp_identity using (true) with check (true);
create policy factor_failures__identity on identity.factor_failures
  for all to saasbtp_identity using (true) with check (true);
