-- The outcome of an assisted recovery in its record (BP002-D3; ADR-ARCH-050 decision 3; contract.md §2, "Records"; #287):
-- the second row of identity.assisted_recovery_records, appended when the recovery ends, after the row of its request
-- (0019__identity__create_assisted_recoveries.sql).
--
-- The entries widen from requested to the three outcomes ADR-ARCH-050 decision 3 names: took_effect, did_not_take_effect
-- and stopped. An assisted recovery is never cancelled: it removes every contact of its account, so no session is signed
-- in with a contact it keeps (TSK-7, BP002-R12). A recovery deleted with its account, when that account ends because a
-- recovery passed its contact to another (BP002-R14, ADR-ARCH-054 decision 3), did not take effect.
--
-- The outcome row repeats the request's row, who asked, the new contact, the operator and what it would replace, with
-- the outcome as its entry and the outcome's date as recorded_at: the columns stay not null, and the record stays
-- append-only, no row updated (ADR-ARCH-050 decision 3). Its retention runs from that date (ADR-ARCH-050 decision 4, #288).
--
-- A recovery has one outcome: the unique index below holds it whichever end commits first (ADR-ARCH-049 decision 6), in
-- addition to the unique (recovery_id, entry) of 0019.
--
-- Lock order (ADR-ARCH-057 decision 5): unchanged. The outcome row is inserted by the unit of work that ends the recovery,
-- which holds its account's row (e); the table is inserted into and never locked. Grants and policies are 0019's: insert
-- and select are granted to saasbtp_identity, update to nobody.
alter table identity.assisted_recovery_records
  drop constraint ck_assisted_recovery_records__entry,
  add constraint ck_assisted_recovery_records__entry check (
    entry in ('requested', 'took_effect', 'did_not_take_effect', 'stopped'));

-- One outcome row per recovery.
create unique index ux_assisted_recovery_records__recovery_id
  on identity.assisted_recovery_records (recovery_id)
  where entry <> 'requested';
