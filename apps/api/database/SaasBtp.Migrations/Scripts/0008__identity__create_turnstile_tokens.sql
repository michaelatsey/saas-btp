-- The Turnstile tokens the identity host has accepted (contract.md §2, "Accepted Turnstile tokens";
-- ADR-ARCH-055 decision 1): the hash of each, kept for its 300 seconds of validity, so that a token is
-- accepted once by the host itself, Cloudflare's own reuse detection being eventually consistent. The
-- token itself is never stored (contract.md §6): token_hash is the SHA-256 of its UTF-8 bytes.
--
-- A row is the first lock of class (b) of ADR-ARCH-057 decision 5: the unit of work that issues a code
-- creates it by an insert that does nothing on conflict, then locks it, before any code challenge row.
-- A row whose expires_at has passed counts for nothing: the next acceptance of its hash renews it.
-- Rows past their expiry are deleted by the identity host's scheduler (contract.md §5).
--
-- The key is the hash and the table has no id: the exception sql.md "Keys" states for this table (it
-- maps no aggregate, and the hash is both the row's identity and the conflict target of the insert).
-- No audit column: the table maps no aggregate root, and contract.md §2 names none (sql.md "Audit /
-- lifecycle").
create table identity.turnstile_tokens (
  token_hash bytea not null,          -- SHA-256 of the token's UTF-8 bytes
  accepted_at timestamptz not null,   -- when the identity host accepted it
  expires_at timestamptz not null,    -- accepted_at plus the token's 300 seconds of validity
  constraint pk_turnstile_tokens primary key (token_hash),
  constraint ck_turnstile_tokens__token_hash check (octet_length(token_hash) = 32),
  constraint ck_turnstile_tokens__expiry check (expires_at = accepted_at + interval '300 seconds')
);

-- The scheduler's pruning reads the rows past their expiry.
create index ix_turnstile_tokens__expires_at on identity.turnstile_tokens (expires_at);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the
-- table, admitted by role (ADR-ARCH-053 decision 3). Nothing is granted to PUBLIC, saasbtp_api,
-- anon, authenticated or service_role.
alter table identity.turnstile_tokens enable row level security;
alter table identity.turnstile_tokens force row level security;

grant select, insert, update, delete on identity.turnstile_tokens to saasbtp_identity;

create policy turnstile_tokens__identity on identity.turnstile_tokens
  for all to saasbtp_identity using (true) with check (true);
