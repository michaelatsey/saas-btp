-- The assisted recovery asked through the platform operator (contract.md §3.4, §4; TSK-9; BP002-R9, BP002-R14;
-- ADR-ARCH-050; ADR-ARCH-056 decision 1; #286): the requests the console records, the record of each recovery they
-- begin, and the wait between two requests for one new contact.
--
-- identity.recoveries admits the kind assisted. No session asks it and no contact it keeps signs its requester in, so
-- requester_session_id and requester_contact_normalized_value are null for it, and only for it. It always adds a
-- contact, the one the requester proved: it removes every other.
--
-- identity.assisted_requests: one row per code the console sent, append-only. The requester's page receives the new
-- contact and its code only, so the former contact named, who asked and the operator are found here by the new contact
-- and the instant its live code was sent, requested_at, which is that instant exactly. A row says nothing of an
-- account: it is written whether or not one holds the former contact. It references no account and no operator by a
-- key: its insert runs while the day's count of codes is held, the last lock of ADR-ARCH-057 decision 5, and a
-- foreign key would take a row lock there.
--
-- identity.assisted_recovery_records: the record ADR-ARCH-050 decision 3 keeps, append-only. Its first row, entry
-- requested, is written with the recovery: who asked, as they named themselves, the new contact, the operator, when,
-- and the means it would replace. The row of its outcome joins it with the sub-issue that writes it (#287), which
-- widens the set of entries. It references neither the recovery nor the account, which are erased before it is.
--
-- identity.assisted_recovery_waits: per new contact, until when another assisted request begins no recovery (one in 30
-- days, ADR-ARCH-056 decision 1). It is apart from identity.recovery_waits: the two budgets are never shared. A
-- request creates the row with no wait, only to hold it, then sets the wait.
--
-- identity.notices admits the assisted recovery's notice, sent with a stop link to every contact of the account, under
-- the recovery's retry rule, as the two other notices of a requested recovery.
--
-- Lock order (ADR-ARCH-057 decision 5): the wait is class (c), taken after the new contact's code challenge and before
-- the account, created by an insert that does nothing on conflict, then locked. The other two tables are inserted into
-- and never locked.
alter table identity.recoveries
  alter column requester_session_id drop not null,
  alter column requester_contact_normalized_value drop not null,
  drop constraint ck_recoveries__kind,
  add constraint ck_recoveries__kind check (kind in ('self_service', 'assisted')),
  add constraint ck_recoveries__requester check (
    (kind = 'self_service') = (requester_session_id is not null)
    and (kind = 'self_service') = (requester_contact_normalized_value is not null)),
  add constraint ck_recoveries__assisted_adds check (kind <> 'assisted' or added_contact_kind is not null);

create table identity.assisted_requests (
  id uuid not null,                              -- the request's UUIDv7
  requester_name varchar(100) not null,          -- who asks, as they name themselves
  former_contact_kind varchar(5) not null,       -- phone or email
  former_contact_value varchar(1016) not null,   -- the former contact named, the length of identity.contacts'
  former_contact_normalized_value varchar(256) not null, -- its normalized value, the length of identity.contacts'
  new_contact_kind varchar(5) not null,          -- phone or email
  new_contact_value varchar(1016) not null,      -- the contact to add, the one the code was sent to
  new_contact_normalized_value varchar(256) not null, -- its normalized value
  operator_id uuid not null,                     -- the operator's account; no foreign key, see above
  requested_at timestamptz not null,             -- the instant the code was sent, that of its challenge
  constraint pk_assisted_requests primary key (id),
  constraint ck_assisted_requests__requester_name check (btrim(requester_name) <> ''),
  constraint ck_assisted_requests__former_contact_kind check (former_contact_kind in ('phone', 'email')),
  constraint ck_assisted_requests__new_contact_kind check (new_contact_kind in ('phone', 'email'))
);

-- The request a code was sent for: one per code.
create unique index ux_assisted_requests__new_contact_normalized_value_requested_at
  on identity.assisted_requests (new_contact_normalized_value, requested_at);

create table identity.assisted_recovery_records (
  id uuid not null,                              -- the row's UUIDv7
  recovery_id uuid not null,                     -- the recovery; no foreign key, see above
  entry varchar(20) not null,                    -- what the row records, a closed set
  requester_name varchar(100) not null,          -- who asked, as they named themselves
  new_contact_kind varchar(5) not null,          -- phone or email
  new_contact_value varchar(1016) not null,      -- the new contact as recorded
  new_contact_normalized_value varchar(256) not null, -- its normalized value
  operator_id uuid not null,                     -- the operator's account; no foreign key, see above
  recorded_at timestamptz not null,              -- when it was recorded: for requested, when the recovery began
  replaces jsonb not null,                       -- the means it would replace: contacts (kind, value), factor
  constraint pk_assisted_recovery_records primary key (id),
  constraint ck_assisted_recovery_records__entry check (entry in ('requested')),
  constraint ck_assisted_recovery_records__requester_name check (btrim(requester_name) <> ''),
  constraint ck_assisted_recovery_records__new_contact_kind check (new_contact_kind in ('phone', 'email')),
  constraint ck_assisted_recovery_records__replaces check (
    jsonb_typeof(replaces -> 'contacts') = 'array' and jsonb_typeof(replaces -> 'factor') = 'boolean')
);

-- Each entry once per recovery, and a recovery's record.
create unique index ux_assisted_recovery_records__recovery_id_entry
  on identity.assisted_recovery_records (recovery_id, entry);

create table identity.assisted_recovery_waits (
  id uuid not null,                              -- the row's UUIDv7
  normalized_value varchar(256) not null,        -- the new contact, normalized
  waits_until timestamptz null,                  -- until when another request begins nothing; null when only held
  constraint pk_assisted_recovery_waits primary key (id)
);

-- The conflict target of the wait's insert, and its lookup.
create unique index ux_assisted_recovery_waits__normalized_value on identity.assisted_recovery_waits (normalized_value);

-- The assisted recovery's notice joins the kinds kept, under the recovery's retry rule.
alter table identity.notices
  drop constraint ck_notices__kind,
  drop constraint ck_notices__recovery_kind,
  add constraint ck_notices__kind check (kind in (
    'contact_added', 'contact_removed', 'contact_changed',
    'factor_registered', 'factor_replaced', 'factor_removed',
    'recovery_requested_stop_link', 'recovery_requested_cancel_only', 'assisted_recovery_requested',
    'recovery_took_effect', 'recovery_stopped', 'recovery_cancelled', 'recovery_did_not_take_effect', 'account_ended')),
  add constraint ck_notices__recovery_kind check (
    (retry_rule = 'recovery') = (kind in (
      'recovery_requested_stop_link', 'recovery_requested_cancel_only', 'assisted_recovery_requested')));

-- Row level security enabled and forced on each table (ADR-ARCH-027 §3); the identity host reads and writes them,
-- admitted by role (ADR-ARCH-053 decision 3). The request and the record are append-only (ADR-ARCH-050 decision 3):
-- no update is granted, and delete is the retention's alone (ADR-ARCH-050 decision 4, #288). Nothing is granted to
-- PUBLIC, saasbtp_api, anon, authenticated or service_role.
alter table identity.assisted_requests enable row level security;
alter table identity.assisted_requests force row level security;
alter table identity.assisted_recovery_records enable row level security;
alter table identity.assisted_recovery_records force row level security;
alter table identity.assisted_recovery_waits enable row level security;
alter table identity.assisted_recovery_waits force row level security;

grant select, insert, delete on identity.assisted_requests to saasbtp_identity;
grant select, insert, delete on identity.assisted_recovery_records to saasbtp_identity;
grant select, insert, update, delete on identity.assisted_recovery_waits to saasbtp_identity;

create policy assisted_requests__identity_select on identity.assisted_requests
  for select to saasbtp_identity using (true);
create policy assisted_requests__identity_insert on identity.assisted_requests
  for insert to saasbtp_identity with check (true);
create policy assisted_requests__identity_delete on identity.assisted_requests
  for delete to saasbtp_identity using (true);
create policy assisted_recovery_records__identity_select on identity.assisted_recovery_records
  for select to saasbtp_identity using (true);
create policy assisted_recovery_records__identity_insert on identity.assisted_recovery_records
  for insert to saasbtp_identity with check (true);
create policy assisted_recovery_records__identity_delete on identity.assisted_recovery_records
  for delete to saasbtp_identity using (true);
create policy assisted_recovery_waits__identity on identity.assisted_recovery_waits
  for all to saasbtp_identity using (true) with check (true);
