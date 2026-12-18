-- The delivery statuses Twilio and Resend report (contract.md §2, "Delivery statuses"; §3.5; ADR-ARCH-045 decision 2;
-- ADR-ARCH-075; #265): recorded for the operator's investigation, never relied on. No code reads them to decide an
-- answer of BP-002; the operator console reads the statuses of the account a recorded dispute's notice names (#288).
--
-- identity.delivery_statuses: one row per report a provider's signed callback carries, as the provider reports it:
-- Twilio's MessageStatus and ErrorCode, Resend's event type and its created_at, under the provider's identifier of
-- the message (Twilio's sid, Resend's email_id). A notice's statuses are read through the identifier that
-- identity.notice_sends keeps for it, joined on (channel, provider_message_id), and through that send to its notice
-- and its account. A code's message keeps no send row, and its statuses are recorded all the same: ADR-ARCH-045
-- decision 4 reconsiders the pumping protection on them.
--
-- A replay is told from a new report as each provider allows. Resend's retries keep their svix-id (event_id), so
-- that two events of one type for one message (two clicks, two delays) are two rows and the retry of either adds
-- none. Twilio's callback carries no event identifier, and Twilio reports each status of a message once (sent or
-- failed, then delivered or undelivered): a status already recorded for a message is a replay. The insert does
-- nothing on either conflict.
--
-- No foreign key to identity.notice_sends: a status may arrive before its send row commits, since the delivery port
-- returns the identifier before the notice's unit of work records it, and a code's message has no send row. No
-- recipient, sender, subject or body is stored: only what identifies the report.
--
-- Lock order (ADR-ARCH-057 decision 5, as ADR-ARCH-075 extends it): the recording unit of work is one insert that
-- does nothing on conflict, in a unit of work of its own that holds no other lock and awaits nothing after it but
-- its commit; it waits at most on a concurrent insert of the same key.
--
-- How long the statuses are kept is decided by no decision yet, as for the notices (ADR-ARCH-066). No audit column:
-- the table maps no aggregate root (sql.md "Audit / lifecycle").
create table identity.delivery_statuses (
  id uuid not null,                              -- the row's UUIDv7
  channel varchar(5) not null,                   -- sms or email, the provider's channel
  provider_message_id varchar(256) not null,     -- the provider's identifier of the message, notice_sends' length
  status varchar(64) not null,                   -- as the provider reports it: Twilio's MessageStatus, Resend's type
  error_code varchar(16) null,                   -- Twilio's ErrorCode; null for Resend and for a status without one
  event_id varchar(256) null,                    -- Resend's svix-id, which its retries keep; null for Twilio
  reported_at timestamptz null,                  -- Resend's created_at; null for Twilio, whose callback has no time
  received_at timestamptz not null,              -- when the identity host recorded it
  constraint pk_delivery_statuses primary key (id),
  constraint ck_delivery_statuses__channel check (channel in ('sms', 'email')),
  constraint ck_delivery_statuses__event_id check ((channel = 'email') = (event_id is not null))
);

-- A Resend event recorded once, whatever its retries.
create unique index ux_delivery_statuses__event_id on identity.delivery_statuses (event_id) where channel = 'email';
-- A Twilio status of a message recorded once, whatever its replays.
create unique index ux_delivery_statuses__provider_message_id_status on identity.delivery_statuses (provider_message_id, status)
  where channel = 'sms';
-- The statuses of a message, joined through identity.notice_sends.
create index ix_delivery_statuses__provider_message_id on identity.delivery_statuses (provider_message_id);

-- Row level security enabled and forced (ADR-ARCH-027 §3); the identity host reads and writes the table, admitted by
-- role (ADR-ARCH-053 decision 3), with the four privileges every identity table grants it (GrantTests), although
-- nothing updates or deletes a status today. Nothing is granted to PUBLIC, saasbtp_api, anon, authenticated or
-- service_role.
alter table identity.delivery_statuses enable row level security;
alter table identity.delivery_statuses force row level security;

grant select, insert, update, delete on identity.delivery_statuses to saasbtp_identity;

create policy delivery_statuses__identity on identity.delivery_statuses
  for all to saasbtp_identity using (true) with check (true);
