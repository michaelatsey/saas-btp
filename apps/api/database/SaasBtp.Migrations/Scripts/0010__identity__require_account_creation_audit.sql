-- The account's creation audit made required (sql.md "Audit / lifecycle": created_at and created_by
-- are NOT NULL, set at creation from the domain, with no database default). This is the contract step
-- of ADR-ARCH-019's split: 0007 added the four audit columns to identity.accounts nullable (expand),
-- and this script runs in a later release, once no running application version writes an account
-- without them.
--
-- No running version writes identity.accounts without them: the Identity module is loaded by the
-- identity host only (ADR-ARCH-058), which no environment runs yet (#292), and every writer in the
-- code sets both values (the accounts' repository, from the Account aggregate root). No row is
-- backfilled. The runner applies this script in its own transaction: a row without its creation
-- audit would fail it and leave the table unchanged.
--
-- updated_at and updated_by stay nullable until an account's first modification (sql.md).
alter table identity.accounts
  alter column created_at set not null,
  alter column created_by set not null;
