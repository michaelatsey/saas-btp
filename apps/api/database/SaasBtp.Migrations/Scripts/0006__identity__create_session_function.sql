-- The session check the API reads (ADR-ARCH-043, ADR-ARCH-053 decision 5): whether one of the
-- caller's own sessions is still active, and nothing else of identity.
--
-- saasbtp_api runs it after validating the token, in a read-only transaction whose first statement
-- sets app.user_id from the token's sub (ADR-ARCH-032 §3 holds). It is security invoker: it reads the
-- authorizations with the caller's own privileges, which are the three columns granted below, through
-- the one policy that admits that role, keyed on its subject. No function of identity is security
-- definer (ADR-ARCH-053 decision 3).

-- True when OpenIddict's authorization sid exists, is valid, and belongs to the subject of the current
-- transaction; false otherwise, without a subject included. On a reused pooled connection a setting
-- defined once reads as an empty string after its transaction, hence nullif (ADR-ARCH-032 §3). The
-- subject is read in a sub-select, so that it is evaluated once per statement. The parameter is
-- written session_is_active.sid. The empty search_path makes every name resolve as written.
create function identity.session_is_active(sid uuid)
returns boolean
language sql
stable
security invoker
set search_path = ''
as $$
  select exists (
    select 1
    from identity.authorizations a
    where a.id = session_is_active.sid
      and a.status = 'valid'
      and a.subject = (select nullif(pg_catalog.current_setting('app.user_id', true), ''))
  )
$$;

-- 0002__access__create_functions.sql closes PUBLIC's default execute for every function the runner
-- creates; this script does not rely on it, so that the module stays extractable (ADR-ARCH-033).
revoke execute on function identity.session_is_active(uuid) from public;

grant usage on schema identity to saasbtp_api;
grant execute on function identity.session_is_active(uuid) to saasbtp_api;

-- The identifier, the subject and the status of the authorizations, and no other column of them nor
-- of any other table of identity.
grant select (id, subject, status) on identity.authorizations to saasbtp_api;

-- saasbtp_api reads only the authorizations of its own subject: no other person's session.
create policy authorizations__api_select on identity.authorizations
  for select to saasbtp_api
  using (authorizations.subject = (select nullif(current_setting('app.user_id', true), '')));
