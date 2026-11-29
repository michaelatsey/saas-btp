-- The accounts' contacts, and the account's audit columns (contract.md §2, "Account" and "Contact";
-- ADR-ARCH-042 decision 2). identity.accounts, ASP.NET Core Identity's user table (0005), now maps
-- the domain's Account aggregate root through the module's AccountUser record: the persistence
-- adapter translates the account to and from that row and the rows of its contacts.
--
-- The account's audit columns (sql.md "Audit / lifecycle": the account is an aggregate root, mapped
-- onto Identity's user table, ADR-ARCH-042 decision 2). They are added nullable, with no default:
-- identity.accounts already exists (0005), and ADR-ARCH-019 splits adding a NOT NULL column without a
-- default across releases, expand first, then contract. #335 makes created_at and created_by NOT
-- NULL in a later release; updated_at and updated_by stay nullable until an account's first
-- modification (sql.md).
--
-- No aggregate_version: the exception sql.md "Optimistic concurrency" states for this root, held
-- outside EF Core's model (amended with this script).
alter table identity.accounts
  add column created_at timestamptz,
  add column created_by varchar(200),   -- MicroKit's Actor.MaxLength, as access.profiles
  add column updated_at timestamptz,
  add column updated_by varchar(200);

-- The contacts an account holds, each confirmed (contract.md §2, "Contact"). The unique index on the
-- normalized value guarantees INV-ACCESS-10 across accounts: two accounts never hold one contact,
-- whatever its writing (contract.md §9). Lengths: an e-mail address the contact reader accepts is at
-- most 254 UTF-16 code units once composed (NFC, MicroKit's Email), and is recorded as entered
-- (ADR-ARCH-052 decision 3), which may be decomposed: no character composes from more than 4 code
-- units (U+1F82, the longest canonical decomposition in .NET 10's Unicode data), so the value is
-- at most 4 x 254 = 1016 characters; its normalized value is Identity's upper-cased NFC form, at most
-- 254, within 256, the length of Identity's own e-mail columns. An E.164 number is at most 16
-- characters. The contacts are deleted with their account, as every
-- other child table of identity.accounts; nothing in BP-002 deletes an account. They are not
-- auditable (sql.md: a child entity's audit is a per-aggregate decision): confirmed_at is their
-- business fact.
create table identity.contacts (
  id uuid not null,                       -- UUIDv7, set by the adapter when the contact is written
  account_id uuid not null,
  kind varchar(5) not null,               -- closed set (sql.md): 'phone' | 'email'
  value varchar(1016) not null,           -- as recorded (ADR-ARCH-052 decisions 2 and 3)
  normalized_value varchar(256) not null, -- the value INV-ACCESS-10's uniqueness is on
  confirmed_at timestamptz not null,      -- when its control was proved (contract.md §2)
  constraint pk_contacts primary key (id),
  constraint fk_contacts__accounts foreign key (account_id) references identity.accounts (id) on delete cascade,
  constraint ck_contacts__kind check (kind in ('phone', 'email'))
);

create unique index ux_contacts__normalized_value on identity.contacts (normalized_value);
create index ix_contacts__account_id on identity.contacts (account_id);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the
-- table, admitted by role (ADR-ARCH-053 decision 3). Nothing is granted to PUBLIC, saasbtp_api,
-- anon, authenticated or service_role.
alter table identity.contacts enable row level security;
alter table identity.contacts force row level security;

grant select, insert, update, delete on identity.contacts to saasbtp_identity;

create policy contacts__identity on identity.contacts
  for all to saasbtp_identity using (true) with check (true);
