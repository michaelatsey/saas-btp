-- The code challenges (contract.md §2, "Code challenge, one per normalized contact"; ADR-ARCH-042
-- decision 2; ADR-ARCH-046; ADR-ARCH-047 decision 1): per normalized contact, the live code's hash, when it
-- was sent and whether it was used; the hashes of the codes it replaced within the rolling hour, so that
-- each is answered as expired; the consecutive failures and the lock's end. A code is never stored, only
-- the hash Identity's password hasher made of it (ADR-ARCH-046 decision 3, contract.md §6).
--
-- A row is class (b) of ADR-ARCH-057 decision 5, after the accepted Turnstile token's row: the unit of work
-- that issues, verifies or uses a code creates the contact's row by an insert that does nothing on conflict
-- on normalized_value, then locks it (for update), so that two first requests for one contact serialize on
-- it. Several rows are locked in ascending order of normalized_value, byte-wise in UTF-8: SQL that
-- orders them for locking sorts with collate "C", never the database's collation.
--
-- The row holds the contact's normalized value only, its key with the challenge's: no kind and no value as
-- recorded, which contract.md §2 does not list. The contact a unit of work read is the challenge's contact.
--
-- Replaced codes: the row keeps exactly what the challenge holds. A replaced code's hash is kept while its
-- sending is within the rolling hour, so that it is answered as expired and not counted (ADR-ARCH-057
-- decision 6); one older than the hour stays until the next operation on that contact, which drops it
-- before anything is compared or counted. No job removes them: it would write class (b) rows outside the
-- units of work of the codes, for no answer that changes. Nothing deletes a challenge.
--
-- aggregate_version is MicroKit's version (sql.md "Optimistic concurrency"): the creating insert writes 1,
-- the value MicroKit's save gives a new root, and every later save bumps it.
--
-- No audit column: the exception sql.md "Audit / lifecycle" states for this table.
create table identity.code_challenges (
  id uuid not null,                         -- the challenge's UUIDv7
  normalized_value varchar(256) not null,   -- the contact's normalized value, the length of identity.contacts'
  live_hash varchar(84) null,               -- the live code's hash: Identity's V3 format, 61 bytes in base 64
  live_sent_at timestamptz null,            -- when the live code was sent
  live_used boolean null,                   -- whether the operation it performed used it
  replaced_codes jsonb not null,            -- the replaced codes, oldest first: [{ "hash", "sent_at" }]
  consecutive_failures integer not null,    -- the consecutive wrong codes since the last correct one
  locked_until timestamptz null,            -- the end of the latest lock
  aggregate_version bigint not null,        -- MicroKit's version
  constraint pk_code_challenges primary key (id),
  constraint ck_code_challenges__live check (
    (live_hash is null and live_sent_at is null and live_used is null)
    or (live_hash is not null and live_sent_at is not null and live_used is not null)),
  constraint ck_code_challenges__replaced_codes check (
    jsonb_typeof(replaced_codes) = 'array' and (live_hash is not null or replaced_codes = '[]'::jsonb)),
  constraint ck_code_challenges__consecutive_failures check (consecutive_failures >= 0)
);

-- The conflict target of the creating insert, and the row's lookup.
create unique index ux_code_challenges__normalized_value on identity.code_challenges (normalized_value);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the table,
-- admitted by role (ADR-ARCH-053 decision 3), with the four privileges every identity table grants it
-- (GrantTests), although nothing deletes a challenge today. Nothing is granted to PUBLIC, saasbtp_api,
-- anon, authenticated or service_role.
alter table identity.code_challenges enable row level security;
alter table identity.code_challenges force row level security;

grant select, insert, update, delete on identity.code_challenges to saasbtp_identity;

create policy code_challenges__identity on identity.code_challenges
  for all to saasbtp_identity using (true) with check (true);
