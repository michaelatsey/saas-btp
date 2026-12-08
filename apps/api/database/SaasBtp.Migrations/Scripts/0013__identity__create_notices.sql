-- The notices (contract.md §2, "Notice"; §3.2, §5, §7; BP002-R15; ADR-ARCH-055 decision 6; ADR-ARCH-066):
-- each change of an account's means, and each step of a recovery, is notified to every contact the
-- account held before it, one row per contact, recorded in the change's unit of work and sent after it
-- commits, then retried by the identity host's scheduler until a provider accepts it.
--
-- identity.notices: the notice to one contact. The recipient is kept as recorded (its kind, its value and
-- its normalized value, as identity.contacts holds them), since a removed contact is no longer there; the
-- send rebuilds it as the module's contact reader restores a stored contact. content holds the value of
-- each placeholder the kind's text names, already masked, cut and formatted: no recorded contact, no code
-- and no link. The two notices that carry the stop link are not kept here: their kind is not in the closed
-- set below (ADR-ARCH-066).
--
-- Retry (ADR-ARCH-055 decision 6): a notice of a pending recovery (retry_rule 'recovery', with its
-- recovery's identifier) is retried until a provider accepts it or the recovery has ended
-- (recovery_ended_at); any other notice (retry_rule 'day') for 24 hours after it was recorded, then given
-- up (gave_up_at) and alerted to the operator (alerted_at). next_attempt_at is a minute after the record at
-- first, so that the scheduler never takes a notice in the minute its change sends it, and takes one whose
-- send was never made; then later after each failure. claimed_until holds a notice for one send, outside
-- any transaction; a claim never recorded lapses at its time. sent_at is the first acceptance; it may be
-- set on a notice already given up, when a send held past the 24 hours is accepted late, so no check ties
-- it to gave_up_at.
--
-- identity.notice_sends: one row per acceptance a provider returned for a notice, under the provider's
-- identifier of the message, so that a delivery status is tied to its notice and its account, and no
-- accepted message is lost when two sends of one notice overlap. A send replayed is recorded once (the
-- unique identifier is the conflict target of its insert).
--
-- identity.daily_notice_counts: per UTC day, the SMS sends of notices (and, with the recovery, of stop
-- codes) a provider accepted, counted once per send row inserted on the day of its acceptance; reached_at
-- is set when the count first goes above the threshold of ADR-ARCH-066, with that threshold, so that a later
-- change of the constant changes neither the text nor the key of an alert already due; it raises one
-- operator alert for the day (alerted_at, claimed_until as in identity.daily_code_counts). It never stops a
-- send. A failed alert's claim is set to the time of its failure rather than cleared, here and on
-- identity.notices, so that the alerts never tried go first and a failing one holds back no other.
--
-- Lock order (ADR-ARCH-057 decision 5, as ADR-ARCH-066 reads it): the insert of a non-recovery notice in a
-- change's unit of work creates fresh rows with no foreign key and no unique key, invisible until commit,
-- so it waits on nothing and takes no class. The units of work that claim, record or alert notices lock
-- their notice rows in ascending id, then insert their send rows, then take the day's notice count last,
-- in the place of (h), in one statement after an insert that does nothing on conflict, awaiting nothing
-- after it but the commit. A recovery's own operations place its notices in (d).
--
-- No foreign key to identity.accounts: a notice outlives its contact and its account (BP002-R14) and stays
-- readable for the operator's investigation (ADR-ARCH-045 decision 2). How long the notices and their
-- recipient values are kept is decided by no decision yet (ADR-ARCH-066). No audit column: the tables map
-- no aggregate root (sql.md "Audit / lifecycle").
create table identity.notices (
  id uuid not null,                              -- the notice's UUIDv7
  account_id uuid not null,                      -- the account whose change it notifies
  recipient_kind varchar(5) not null,            -- phone or email
  recipient_value varchar(1016) not null,        -- the contact as recorded, the length of identity.contacts'
  recipient_normalized_value varchar(256) not null, -- its normalized value, the length of identity.contacts'
  kind varchar(30) not null,                     -- the notice's kind (contract.md §7), a closed set
  content jsonb not null,                        -- the placeholders' values: { "date": "...", "contact": "..." }
  event_at timestamptz not null,                 -- when the change took place
  retry_rule varchar(8) not null,                -- day or recovery
  recovery_id uuid null,                         -- the pending recovery of a 'recovery' notice
  recovery_ended_at timestamptz null,            -- when that recovery ended: no retry after it
  recorded_at timestamptz not null,              -- when the change's unit of work recorded it
  attempts integer not null,                     -- the failed sends recorded
  next_attempt_at timestamptz not null,          -- from when the scheduler may send it
  claimed_until timestamptz null,                -- until when one send holds it
  sent_at timestamptz null,                      -- its first acceptance by a provider
  gave_up_at timestamptz null,                   -- when a 'day' notice stopped being retried
  alerted_at timestamptz null,                   -- when the operator was alerted that it was given up
  alert_claimed_until timestamptz null,          -- until when one send of that alert holds it
  constraint pk_notices primary key (id),
  constraint ck_notices__recipient_kind check (recipient_kind in ('phone', 'email')),
  constraint ck_notices__kind check (kind in (
    'contact_added', 'contact_removed', 'contact_changed',
    'factor_registered', 'factor_replaced', 'factor_removed',
    'recovery_requested_cancel_only', 'recovery_took_effect', 'recovery_stopped',
    'recovery_cancelled', 'recovery_did_not_take_effect', 'account_ended')),
  constraint ck_notices__content check (jsonb_typeof(content) = 'object'),
  constraint ck_notices__retry_rule check (retry_rule in ('day', 'recovery')),
  constraint ck_notices__recovery check ((retry_rule = 'recovery') = (recovery_id is not null)),
  constraint ck_notices__recovery_kind check ((retry_rule = 'recovery') = (kind = 'recovery_requested_cancel_only')),
  constraint ck_notices__recovery_ended check (recovery_ended_at is null or recovery_id is not null),
  constraint ck_notices__attempts check (attempts >= 0),
  constraint ck_notices__gave_up check (gave_up_at is null or retry_rule = 'day'),
  constraint ck_notices__alerted check (alerted_at is null or gave_up_at is not null),
  constraint ck_notices__alert_claimed check (alert_claimed_until is null or (gave_up_at is not null and alerted_at is null))
);

-- The notices the scheduler may still send, by when it may.
create index ix_notices__next_attempt_at on identity.notices (next_attempt_at) where sent_at is null;
-- A delivery status's notices and an investigation's, by account (#265).
create index ix_notices__account_id on identity.notices (account_id);
-- The notices of a recovery, which its end stops retrying.
create index ix_notices__recovery_id on identity.notices (recovery_id) where recovery_id is not null;
-- The notices given up whose alert is still to be sent.
create index ix_notices__gave_up_at on identity.notices (gave_up_at) where alerted_at is null;

create table identity.notice_sends (
  id uuid not null,                              -- the send's UUIDv7
  notice_id uuid not null,                       -- the notice the provider accepted
  channel varchar(5) not null,                   -- sms or email
  provider_message_id varchar(256) not null,     -- the provider's identifier: Twilio's sid, Resend's id
  accepted_at timestamptz not null,              -- when the delivery port returned the acceptance
  constraint pk_notice_sends primary key (id),
  constraint fk_notice_sends__notices foreign key (notice_id) references identity.notices (id) on delete restrict,
  constraint ck_notice_sends__channel check (channel in ('sms', 'email'))
);

-- The conflict target of the send's insert, and a delivery status's lookup (#265).
create unique index ux_notice_sends__provider_message_id on identity.notice_sends (provider_message_id);
create index ix_notice_sends__notice_id on identity.notice_sends (notice_id);

create table identity.daily_notice_counts (
  id uuid not null,                              -- the row's UUIDv7
  day date not null,                             -- the UTC day counted
  sms_count integer not null,                    -- the SMS sends accepted that day
  reached_at timestamptz null,                   -- when the count first went above the threshold
  threshold integer null,                        -- the threshold it went above then, which the alert names
  alerted_at timestamptz null,                   -- when the day's alert was sent
  claimed_until timestamptz null,                -- until when one send of that alert holds it
  constraint pk_daily_notice_counts primary key (id),
  constraint ck_daily_notice_counts__sms_count check (sms_count >= 0),
  constraint ck_daily_notice_counts__threshold check ((reached_at is null) = (threshold is null) and (threshold is null or threshold > 0)),
  constraint ck_daily_notice_counts__alerted check (alerted_at is null or reached_at is not null),
  constraint ck_daily_notice_counts__claimed check (claimed_until is null or (reached_at is not null and alerted_at is null))
);

-- The conflict target of the day's insert, and the day's lookup.
create unique index ux_daily_notice_counts__day on identity.daily_notice_counts (day);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the tables,
-- admitted by role (ADR-ARCH-053 decision 3), with the four privileges every identity table grants it
-- (GrantTests), although nothing deletes a notice, a send or a day's count today. Nothing is granted to
-- PUBLIC, saasbtp_api, anon, authenticated or service_role.
alter table identity.notices enable row level security;
alter table identity.notices force row level security;
alter table identity.notice_sends enable row level security;
alter table identity.notice_sends force row level security;
alter table identity.daily_notice_counts enable row level security;
alter table identity.daily_notice_counts force row level security;

grant select, insert, update, delete on identity.notices to saasbtp_identity;
grant select, insert, update, delete on identity.notice_sends to saasbtp_identity;
grant select, insert, update, delete on identity.daily_notice_counts to saasbtp_identity;

create policy notices__identity on identity.notices
  for all to saasbtp_identity using (true) with check (true);
create policy notice_sends__identity on identity.notice_sends
  for all to saasbtp_identity using (true) with check (true);
create policy daily_notice_counts__identity on identity.daily_notice_counts
  for all to saasbtp_identity using (true) with check (true);
