-- The one fact of Access the Identity module reads (ADR-ARCH-054 decision 1; BP-002 contract.md §1):
-- whether an account has a profile, which BP002-R14 asks of a recovery's new contact, at its request
-- and again at its effect. A person has a profile as soon as they take part in a relation, and keeps
-- it once every relation has ended (INV-ACCESS-01).
--
-- saasbtp_identity receives usage on access, the select of access.profiles(user_id) and the execution
-- of this function, and nothing else of Access: it writes nothing here. The role is created by
-- infra/supabase/roles.sql before any script runs (ADR-ARCH-053 decision 1); this script assumes it.

-- True when a profile has that account's identifier. It is security invoker: it reads the profiles
-- with the caller's own privileges, which for saasbtp_identity are the column granted below, through
-- the policy that admits that role alone. Identity's flows have no subject (ADR-ARCH-053 decision 3),
-- so the policy reads no app.user_id. The parameter is written account_has_profile.account_id. The
-- empty search_path makes every name resolve as written.
create function access.account_has_profile(account_id uuid)
returns boolean
language sql
stable
security invoker
set search_path = ''
as $$
  select exists (
    select 1
    from access.profiles p
    where p.user_id = account_has_profile.account_id
  )
$$;

-- 0002__access__create_functions.sql closes PUBLIC's default execute for every function the runner
-- creates; this script does not rely on it, as 0006 does not.
revoke execute on function access.account_has_profile(uuid) from public;

grant usage on schema access to saasbtp_identity;
grant execute on function access.account_has_profile(uuid) to saasbtp_identity;

-- The account's identifier of the profiles, and no other column of them nor of any other table of
-- access.
grant select (user_id) on access.profiles to saasbtp_identity;

-- saasbtp_identity reads every profile's user_id: whether an account has a profile is asked of an
-- account other than any subject. The policy names that role alone; saasbtp_api's policies on the
-- profiles (0003) are unchanged.
create policy profiles__identity_select on access.profiles
  for select to saasbtp_identity
  using (true);
