-- The stop page's tries of one notice (contract.md §3.3; BP002-R11; ADR-ARCH-049 decisions 3 and 4; #284): the stop
-- codes sent to its contact, the one that may be used, and the wrong factor codes.
--
-- identity.notice_stops: at most one row per notice, created when its stop page is first used, so that every send of a
-- notice, whose links carry different secrets (identity.notice_stop_secrets), shares one interval, one code and one wait,
-- and that no other notice's, nor the contact's sign-in challenge, touches them (ADR-ARCH-056 decision 3). The codes
-- are hashes only (ADR-ARCH-046 decision 3); replaced_codes has the form of identity.code_challenges', and is kept when
-- the live code is withdrawn, so that the codes before it stay answered as expired (ADR-ARCH-057 decision 6).
--
-- The acceptance of a stop code by a provider is a row of identity.notice_sends, under its notice, as a send of the notice
-- itself is: from here on that table holds both, and an SMS of either counts in identity.daily_notice_counts
-- (ADR-ARCH-066 decision 4, ADR-ARCH-080). Only a send of the notice itself sets notices.sent_at.
--
-- Lock order (ADR-ARCH-057 decision 5): class (d), the row of the notice first, for update, then this one, created by an
-- insert that does nothing on conflict, then locked. Erased with its notice (ADR-ARCH-079 decision 2) by the cascade.
create table identity.notice_stops (
  id uuid not null,                              -- the row's UUIDv7
  notice_id uuid not null,                       -- the notice whose stop page is used
  codes_sent integer not null,                   -- the stop codes sent, those a provider definitely refused excluded
  next_code_at timestamptz null,                 -- from when the next may be sent; null: at once
  code_hash varchar(84) null,                    -- the latest code's hash: Identity's V3 format, as code_challenges.live_hash
  code_sent_at timestamptz null,                 -- when that code was sent
  code_failures integer null,                    -- the wrong codes entered since; 5 void it
  replaced_codes jsonb not null,                 -- the codes it replaced, oldest first: [{ "hash", "sent_at" }]
  factor_failures integer not null,              -- the wrong factor codes since the last wait began
  factor_waits_until timestamptz null,           -- the end of the latest wait of the factor's path
  constraint pk_notice_stops primary key (id),
  constraint fk_notice_stops__notices foreign key (notice_id) references identity.notices (id) on delete cascade,
  constraint ck_notice_stops__codes_sent check (codes_sent >= 0),
  constraint ck_notice_stops__code check (
    (code_hash is null) = (code_sent_at is null)
    and (code_hash is null) = (code_failures is null)
    and (code_hash is null or (codes_sent > 0 and next_code_at is not null))),
  constraint ck_notice_stops__code_failures check (code_failures between 0 and 5),
  constraint ck_notice_stops__replaced_codes check (jsonb_typeof(replaced_codes) = 'array'),
  constraint ck_notice_stops__factor_failures check (factor_failures between 0 and 4)
);

-- The conflict target of the creating insert, and the row's lookup.
create unique index ux_notice_stops__notice_id on identity.notice_stops (notice_id);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the table, admitted by role
-- (ADR-ARCH-053 decision 3). Nothing is granted to PUBLIC, saasbtp_api, anon, authenticated or service_role.
alter table identity.notice_stops enable row level security;
alter table identity.notice_stops force row level security;

grant select, insert, update, delete on identity.notice_stops to saasbtp_identity;

create policy notice_stops__identity on identity.notice_stops
  for all to saasbtp_identity using (true) with check (true);
