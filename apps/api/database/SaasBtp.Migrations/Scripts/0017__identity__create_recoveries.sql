-- The recoveries of an account (contract.md §2, "Recovery"; §3.2; TSK-6; BP002-R8 to BP002-R15; ADR-ARCH-049;
-- ADR-ARCH-056; #281), the waits between two requests, and the secrets of the stop links their notices carry
-- (ADR-ARCH-077).
--
-- identity.recoveries: one row per recovery asked. It is pending while outcome is null, and a partial unique key
-- holds at most one pending per account (BP002-R12), whatever the code checks before its insert. kind is who asked
-- it: self_service here; the operator's assisted recovery widens the set with the sub-issue that creates it (#286).
-- The contact it adds is kept as recorded, its kind, its value and its normalized value together, and joins
-- identity.contacts only when the recovery takes effect. requester_session_id and
-- requester_contact_normalized_value are the session that asked and the contact it was signed in with, under which a
-- stop or a cancellation makes the next request wait (ADR-ARCH-056 decision 1). Nothing sets an outcome yet: the
-- effect (#282), the cancellation (#283) and the stop (#284) do.
--
-- identity.recovery_removals: the contacts a recovery removes, as the account held them at the request. They stay in
-- identity.contacts, suspended, until the effect, so this keeps copies and no reference to those rows: after the
-- effect the row of the contact is gone, and this one still says what was removed. Whether the factor goes too is
-- recoveries.removes_factor.
--
-- identity.recovery_waits: per contact self-service recoveries were asked through, how many were stopped or
-- cancelled in a row, until when the next request is refused and when the last one ended, which the 30-day reset is
-- counted from (ADR-ARCH-056 decision 1). A request creates the row with no wait, only to hold it; the stop and the
-- cancellation write the wait.
--
-- identity.notice_stop_secrets: one row per send of a stop-link notice, the SHA-256 of the secret drawn for that
-- send, never the secret: 128 random bits need no salt (ADR-ARCH-049 decision 3). A notice's links all stay valid
-- until its recovery ends, since a send the provider reports failed may still have arrived, so a retry adds a row
-- and replaces none.
--
-- identity.notices admits the stop-link notice (its two checks below, widened): its content holds neither the link
-- nor the secret, and its retry rule is 'recovery', as the cancel-only notice's. 0013 left it out because the link
-- could not be stored; ADR-ARCH-077 draws it at each send instead.
--
-- Lock order (ADR-ARCH-057 decision 5): a request takes its wait's row in class (c), created by an insert that does
-- nothing on conflict, then locked, before the account. A recovery and its removals are rows of the account, class
-- (e): they are written only under the account's row held for update, and a read under that row held either way sees
-- every recovery committed before it. The stop secrets are class (d), inserted by the unit of work that claims their
-- notices, once those rows are locked in ascending id; the foreign key's check of the notice waits on nothing, its
-- row being held by that unit of work.
--
-- A recovery is an aggregate of its own, so deleting its account does not delete it: the account's deletion is refused
-- while it has one (MicroKit refuses a cascade between aggregates). Its removals go with it. Its notices outlive it
-- (0013), so notices.recovery_id keeps no foreign key. Only identity.recoveries maps an aggregate root: it carries the audit
-- columns and the aggregate version (sql.md "Audit / lifecycle", "Optimistic concurrency").
create table identity.recoveries (
  id uuid not null,                              -- the recovery's UUIDv7
  account_id uuid not null,                      -- the account it recovers
  kind varchar(12) not null,                     -- who asked it, a closed set
  removes_factor boolean not null,               -- whether it removes the account's stronger factor
  added_contact_kind varchar(5) null,            -- phone or email; null when it adds no contact
  added_contact_value varchar(1016) null,        -- the contact it adds as recorded, the length of identity.contacts'
  added_contact_normalized_value varchar(256) null, -- its normalized value, the length of identity.contacts'
  requester_session_id uuid not null,            -- the session that asked it
  requester_contact_normalized_value varchar(256) not null, -- the contact that session was signed in with
  requested_at timestamptz not null,             -- when it was asked
  due_at timestamptz not null,                   -- from when it may take effect: 7 days later
  outcome varchar(20) null,                      -- how it ended, a closed set; null while pending
  ended_at timestamptz null,                     -- when it ended; null while pending
  created_at timestamptz not null,               -- audit
  created_by varchar(200) not null,              -- audit, the domain's Actor
  updated_at timestamptz null,                   -- audit; null until the first change
  updated_by varchar(200) null,                  -- audit; null with updated_at
  aggregate_version bigint not null,             -- MicroKit's concurrency token
  constraint pk_recoveries primary key (id),
  constraint fk_recoveries__accounts foreign key (account_id) references identity.accounts (id) on delete restrict,
  constraint ck_recoveries__kind check (kind in ('self_service')),
  constraint ck_recoveries__added_contact_kind check (added_contact_kind in ('phone', 'email')),
  constraint ck_recoveries__added_contact check (
    (added_contact_kind is null) = (added_contact_value is null)
    and (added_contact_kind is null) = (added_contact_normalized_value is null)),
  constraint ck_recoveries__due check (due_at > requested_at),
  constraint ck_recoveries__outcome check (outcome in ('took_effect', 'stopped', 'cancelled', 'did_not_take_effect')),
  constraint ck_recoveries__ended check ((outcome is null) = (ended_at is null)),
  constraint ck_recoveries__updated check ((updated_at is null) = (updated_by is null))
);

-- At most one pending recovery per account (BP002-R12), and its lookup.
create unique index ux_recoveries__account_id on identity.recoveries (account_id) where outcome is null;

create table identity.recovery_removals (
  id uuid not null,                              -- the row's UUIDv7
  recovery_id uuid not null,                     -- the recovery that removes it
  kind varchar(5) not null,                      -- phone or email
  value varchar(1016) not null,                  -- the contact as recorded, the length of identity.contacts'
  normalized_value varchar(256) not null,        -- its normalized value, the length of identity.contacts'
  constraint pk_recovery_removals primary key (id),
  constraint fk_recovery_removals__recoveries foreign key (recovery_id) references identity.recoveries (id) on delete cascade,
  constraint ck_recovery_removals__kind check (kind in ('phone', 'email'))
);

-- A contact removed once by a recovery, and a recovery's removals.
create unique index ux_recovery_removals__recovery_id_normalized_value
  on identity.recovery_removals (recovery_id, normalized_value);

create table identity.recovery_waits (
  id uuid not null,                              -- the row's UUIDv7
  normalized_value varchar(256) not null,        -- the contact the requests were made through, normalized
  stops integer not null,                        -- the requests stopped or cancelled in a row; 0 when none
  waits_until timestamptz null,                  -- until when the next request is refused; null when stops is 0
  last_ended_at timestamptz null,                -- when the last one was stopped or cancelled; null when stops is 0
  constraint pk_recovery_waits primary key (id),
  constraint ck_recovery_waits__stops check (stops >= 0),
  constraint ck_recovery_waits__wait check (
    (stops = 0) = (waits_until is null) and (stops = 0) = (last_ended_at is null))
);

-- The conflict target of the wait's insert, and its lookup.
create unique index ux_recovery_waits__normalized_value on identity.recovery_waits (normalized_value);

create table identity.notice_stop_secrets (
  id uuid not null,                              -- the row's UUIDv7
  notice_id uuid not null,                       -- the notice whose send carried the secret
  secret_sha256 bytea not null,                  -- the SHA-256 of the secret as written in the link
  issued_at timestamptz not null,                -- when the send was claimed and the secret drawn
  constraint pk_notice_stop_secrets primary key (id),
  constraint fk_notice_stop_secrets__notices foreign key (notice_id) references identity.notices (id) on delete cascade,
  constraint ck_notice_stop_secrets__secret_sha256 check (octet_length(secret_sha256) = 32)
);

-- The lookup of a presented secret (#284).
create unique index ux_notice_stop_secrets__secret_sha256 on identity.notice_stop_secrets (secret_sha256);
create index ix_notice_stop_secrets__notice_id on identity.notice_stop_secrets (notice_id);

-- The stop-link notice joins the kinds kept, under the recovery's retry rule.
alter table identity.notices
  drop constraint ck_notices__kind,
  drop constraint ck_notices__recovery_kind,
  add constraint ck_notices__kind check (kind in (
    'contact_added', 'contact_removed', 'contact_changed',
    'factor_registered', 'factor_replaced', 'factor_removed',
    'recovery_requested_stop_link', 'recovery_requested_cancel_only', 'recovery_took_effect', 'recovery_stopped',
    'recovery_cancelled', 'recovery_did_not_take_effect', 'account_ended')),
  add constraint ck_notices__recovery_kind check (
    (retry_rule = 'recovery') = (kind in ('recovery_requested_stop_link', 'recovery_requested_cancel_only')));

-- Row level security enabled and forced on each table (ADR-ARCH-027 §3); the identity host reads and writes them,
-- admitted by role (ADR-ARCH-053 decision 3). Nothing is granted to PUBLIC, saasbtp_api, anon, authenticated or
-- service_role.
alter table identity.recoveries enable row level security;
alter table identity.recoveries force row level security;
alter table identity.recovery_removals enable row level security;
alter table identity.recovery_removals force row level security;
alter table identity.recovery_waits enable row level security;
alter table identity.recovery_waits force row level security;
alter table identity.notice_stop_secrets enable row level security;
alter table identity.notice_stop_secrets force row level security;

grant select, insert, update, delete on identity.recoveries to saasbtp_identity;
grant select, insert, update, delete on identity.recovery_removals to saasbtp_identity;
grant select, insert, update, delete on identity.recovery_waits to saasbtp_identity;
grant select, insert, update, delete on identity.notice_stop_secrets to saasbtp_identity;

create policy recoveries__identity on identity.recoveries
  for all to saasbtp_identity using (true) with check (true);
create policy recovery_removals__identity on identity.recovery_removals
  for all to saasbtp_identity using (true) with check (true);
create policy recovery_waits__identity on identity.recovery_waits
  for all to saasbtp_identity using (true) with check (true);
create policy notice_stop_secrets__identity on identity.notice_stop_secrets
  for all to saasbtp_identity using (true) with check (true);
