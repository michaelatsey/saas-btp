-- The disputes the operator records, and the retention of the records kept 2 years (contract.md §3.4, §5; TSK-8;
-- BP002-AC-60; ADR-ARCH-050 decisions 2 to 5; ADR-ARCH-081; #288).
--
-- identity.dispute_records: one row per dispute, append-only (ADR-ARCH-050 decision 3): the notice the person does not
-- recognize, what they reported, the operator, when, and the path they were directed to (TSK-8: remove the contact,
-- TSK-4; a recovery of their own, TSK-6; an assisted recovery, TSK-9). Its notice is a foreign key, on delete restrict:
-- a notice is never erased while a dispute record refers to it (ADR-ARCH-079 decision 2), and a dispute's insert racing
-- that erasure fails rather than refer to nothing. The operator is no foreign key, as in 0019.
--
-- Retention (ADR-ARCH-050 decision 4, ADR-ARCH-081): a dispute 2 years after its recorded_at, an assisted request 2 years
-- after its requested_at, and an assisted recovery's record 2 years after its outcome row's recorded_at, both rows
-- together; a pending recovery's record, which has no outcome row, is kept. The scheduler's retention job deletes them.
-- saasbtp_identity keeps select, insert and delete on the three tables, never update. Their delete policies admit only a
-- record past its 2 years by the database's own clock, the calendar computed in UTC whatever the session's time zone, so
-- that no connection of that role deletes a record younger by its stored date, or a pending recovery's record, whatever
-- the application's clock says at deletion. They replace 0019's delete policies, which admitted any row. What remains
-- (ADR-ARCH-081 decision 5): code running as saasbtp_identity can delete a record already past its 2 years, and an
-- architecture test holds that only the retention job's code does; and the stored dates are the application's, which
-- the insert policies do not bound, so a record written back-dated is admitted for deletion that much earlier.
--
-- An assisted recovery's record is deleted whole: a deferred constraint trigger refuses, at commit, a deleted row whose
-- recovery still has a row, and an outcome row whose recovery has no requested row. A pending recovery's single requested
-- row is admitted. The function is security invoker (ADR-ARCH-053 decision 3) and PUBLIC does not execute it.
--
-- Lock order (ADR-ARCH-057 decision 5, extended by ADR-ARCH-081): a dispute's insert takes its notice's row in class (d),
-- the foreign key's key share, and nothing else. The retention job takes no class: nothing locks the records' rows.
create table identity.dispute_records (
  id uuid not null,                              -- the dispute's UUIDv7
  notice_id uuid not null,                       -- the notice disputed
  reported varchar(1000) not null,               -- what the person reported
  path varchar(30) not null,                     -- the path the person was directed to, a closed set
  operator_id uuid not null,                     -- the operator's account; no foreign key, as in 0019
  recorded_at timestamptz not null,              -- when the operator recorded it
  constraint pk_dispute_records primary key (id),
  constraint fk_dispute_records__notices foreign key (notice_id) references identity.notices (id) on delete restrict,
  constraint ck_dispute_records__reported check (btrim(reported) <> ''),
  constraint ck_dispute_records__path check (path in ('remove_contact', 'self_service_recovery', 'assisted_recovery'))
);

-- The notices' erasure skips a notice a dispute refers to, and the foreign key's check on a notice's delete.
create index ix_dispute_records__notice_id on identity.dispute_records (notice_id);

alter table identity.dispute_records enable row level security;
alter table identity.dispute_records force row level security;

grant select, insert, delete on identity.dispute_records to saasbtp_identity;

create policy dispute_records__identity_select on identity.dispute_records
  for select to saasbtp_identity using (true);
create policy dispute_records__identity_insert on identity.dispute_records
  for insert to saasbtp_identity with check (true);
create policy dispute_records__identity_delete on identity.dispute_records
  for delete to saasbtp_identity
  using (recorded_at <= ((now() at time zone 'UTC') - interval '2 years') at time zone 'UTC');

drop policy assisted_requests__identity_delete on identity.assisted_requests;
create policy assisted_requests__identity_delete on identity.assisted_requests
  for delete to saasbtp_identity
  using (requested_at <= ((now() at time zone 'UTC') - interval '2 years') at time zone 'UTC');

-- A row of an assisted recovery's record goes once its recovery's outcome row is 2 years old. The subquery meets only
-- the select policy, true, so the policy does not recurse.
drop policy assisted_recovery_records__identity_delete on identity.assisted_recovery_records;
create policy assisted_recovery_records__identity_delete on identity.assisted_recovery_records
  for delete to saasbtp_identity
  using (exists (
    select 1 from identity.assisted_recovery_records outcome
    where outcome.recovery_id = assisted_recovery_records.recovery_id
      and outcome.entry <> 'requested'
      and outcome.recorded_at <= ((now() at time zone 'UTC') - interval '2 years') at time zone 'UTC'));

create function identity.assisted_recovery_record_kept_whole()
returns trigger
language plpgsql
security invoker
set search_path = ''
as $$
begin
  if tg_op = 'DELETE' then
    if exists (select 1 from identity.assisted_recovery_records r where r.recovery_id = old.recovery_id) then
      raise exception 'an assisted recovery''s record is deleted whole: recovery % keeps a row', old.recovery_id
        using errcode = 'integrity_constraint_violation';
    end if;
    return old;
  end if;

  if new.entry <> 'requested' and not exists (
    select 1 from identity.assisted_recovery_records r where r.recovery_id = new.recovery_id and r.entry = 'requested') then
    raise exception 'an assisted recovery''s outcome row needs its requested row: recovery %', new.recovery_id
      using errcode = 'integrity_constraint_violation';
  end if;
  return new;
end;
$$;

revoke execute on function identity.assisted_recovery_record_kept_whole() from public;

create constraint trigger assisted_recovery_records__kept_whole
  after insert or delete on identity.assisted_recovery_records
  deferrable initially deferred
  for each row execute function identity.assisted_recovery_record_kept_whole();
