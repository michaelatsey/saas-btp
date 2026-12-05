-- The daily ceiling counts (contract.md §2, "Daily ceiling counts"; ADR-ARCH-055 decision 5): per route
-- and per day (UTC), the code requests counted against the route's ceiling, sms for a phone number and
-- email for an address. The count resets at midnight UTC by starting a new day's row.
--
-- A row is class (h) of ADR-ARCH-057 decision 5, the day-wide counts, locked last in a unit of work: the
-- unit of work that counts a code request creates the day's row by an insert that does nothing on
-- conflict, then locks it, then changes it in one statement, and awaits nothing after it. A request
-- over the ceiling is refused and counted nowhere (code_count stays at most what was counted).
--
-- The thresholds of the operator's alerts (ADR-ARCH-062): half_reached_at and full_reached_at are set by
-- the statement that brings the count to half the ceiling, or to the ceiling, or that is refused at it,
-- and never cleared, so that a ceiling changed during the day erases no alert due. The scheduler's alert
-- job claims an alert due in a short unit of work of its own (half_claimed_until, full_claimed_until: until
-- when no other run claims it), sends it outside any transaction, then, in another unit of work, sets
-- half_alerted_at or full_alerted_at once it is sent, or clears its claim when the send failed; a claim
-- never recorded lapses at its time, and the alert is sent again. No row is locked while a provider
-- answers. Past days' rows are deleted by the identity host's scheduler once no alert of theirs is due.
--
-- The key is the route and the day and the table has no id: the exception sql.md "Keys" states for this
-- table (it maps no aggregate, and the route and day are both the row's identity and the conflict target
-- of the insert). No audit column: the table maps no aggregate root (sql.md "Audit / lifecycle").
create table identity.daily_code_counts (
  route varchar(5) not null,          -- sms or email
  day date not null,                  -- the UTC day counted
  code_count integer not null,        -- the code requests counted that day, never over the ceiling then in force
  half_reached_at timestamptz null,   -- when the count first reached half the ceiling
  full_reached_at timestamptz null,   -- when the count first reached the ceiling, or a request was refused at it
  half_alerted_at timestamptz null,   -- when the 50 % alert was sent
  full_alerted_at timestamptz null,   -- when the 100 % alert was sent
  half_claimed_until timestamptz null, -- until when a run of the alert job holds the 50 % alert to send it
  full_claimed_until timestamptz null, -- until when a run of the alert job holds the 100 % alert to send it
  constraint pk_daily_code_counts primary key (route, day),
  constraint ck_daily_code_counts__route check (route in ('sms', 'email')),
  constraint ck_daily_code_counts__code_count check (code_count >= 0),
  constraint ck_daily_code_counts__half_alerted check (half_alerted_at is null or half_reached_at is not null),
  constraint ck_daily_code_counts__full_alerted check (full_alerted_at is null or full_reached_at is not null),
  constraint ck_daily_code_counts__half_claimed check (half_claimed_until is null or (half_reached_at is not null and half_alerted_at is null)),
  constraint ck_daily_code_counts__full_claimed check (full_claimed_until is null or (full_reached_at is not null and full_alerted_at is null))
);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the
-- table, admitted by role (ADR-ARCH-053 decision 3). Nothing is granted to PUBLIC, saasbtp_api,
-- anon, authenticated or service_role.
alter table identity.daily_code_counts enable row level security;
alter table identity.daily_code_counts force row level security;

grant select, insert, update, delete on identity.daily_code_counts to saasbtp_identity;

create policy daily_code_counts__identity on identity.daily_code_counts
  for all to saasbtp_identity using (true) with check (true);
