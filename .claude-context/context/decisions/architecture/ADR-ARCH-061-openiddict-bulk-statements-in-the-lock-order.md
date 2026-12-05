# ADR-ARCH-061 — OpenIddict's bulk statements on token and authorization rows in the identity host's lock order, and the session a redeemed token or code presented again ends

Status: accepted
Date: 2026-12-05
Refs: issue #346; parent #255; #274; #266 and its pull request #348; ADR-ARCH-043 decision 2;
ADR-ARCH-044 decisions 1, 2, 3, 5 and 7; ADR-ARCH-053 decision 6; ADR-ARCH-054 decision 3; ADR-ARCH-057
decisions 4, 5 and 11; ADR-ARCH-059 decision 4; ADR-ORG-004.

## Context
ADR-ARCH-057 decision 5 sets one lock order for every unit of work of the identity host, (a) to (h),
and states that "a deadlock PostgreSQL reports despite this order is a defect: answered 500 and
logged, never retried silently". Its class (f) is OpenIddict's token rows, (g) its authorization
rows; it orders the classes, not the rows within one.

OpenIddict.EntityFrameworkCore 7.9.0 changes those rows with bulk statements (`ExecuteUpdateAsync`,
`ExecuteDeleteAsync`), compiled for .NET (`SUPPORTS_BULK_DBSET_OPERATIONS`, `Directory.Build.targets`)
and run unless `DisableBulkOperations` is set. `OpenIddictEntityFrameworkCoreTokenStore.PruneAsync`
deletes batches of at most 1,000 old tokens; `RevokeByAuthorizationIdAsync` sets every token of an
authorization that is not revoked to revoked, in one `update` with no order. PostgreSQL states no
order for the rows a multi-row `update` or `delete` locks: "SQL does not promise to deliver the
results of a query in any particular order unless ORDER BY is used" (SELECT), and no page read states
one for those commands. The two statements can therefore lock the old redeemed tokens of one
authorization in opposite orders and deadlock.

#266 runs the prune in the scheduler, in one unit of work, under a `lock_timeout` of half the
database's `deadlock_timeout` (`OpenIddictPruning.cs`); that narrows the exposure, and left it to
this ADR. Its pull request #348 also recorded, in that file's remarks, that after one failed
statement OpenIddict's prune keeps looping on the aborted transaction (#346, comment from #348's
review).

Delivering this ADR, two further gaps showed in the path that ends a session after a redeemed token
is presented again (OpenIddict.Server 7.9.0, `OpenIddictServerHandlers.Protection.cs`,
`ValidateTokenEntry`, lines 1241 to 1276): OpenIddict catches any failure of the revocation, so the
identity host never sees it; and it keeps the authorization valid after a replayed authorization
code, so the session's access tokens, which only the session check refuses, stay accepted.

## Decision
0. **Status.** Accepted in the pull request of #346; the maintainer's review before the merge is the
   control (ADR-ORG-004 §4), as for ADR-ARCH-057 decision 0 and ADR-ARCH-060.

1. **The statements concerned** (OpenIddict.EntityFrameworkCore 7.9.0, `src/OpenIddict.EntityFrameworkCore/Stores/`),
   each with its callers in the identity host or the reason it has none:
   - token `PruneAsync` (line 583) and authorization `PruneAsync` (line 572): the
     scheduler's pruning unit of work (`OpenIddictPruning.cs`; ADR-ARCH-053 decision 6). The managers
     forward to the stores (`OpenIddictTokenManager.cs` lines 848 and 849,
     `OpenIddictAuthorizationManager.cs` lines 741 and 742);
   - token `RevokeByAuthorizationIdAsync` (line 848, its statement at line 862): OpenIddict's
     `ValidateTokenEntry`, on a redeemed token presented again (an authorization code, or a refresh
     token beyond the leeway: line 1252), the only bulk statement OpenIddict.Server and
     OpenIddict.Core call themselves on a request; and ending one session, or several (decision 5).
     OpenIddict.Quartz, which the identity host does not use, calls the managers' `PruneAsync`;
   - token `RevokeBySubjectAsync` (line 918, statement at line 931) and authorization
     `RevokeBySubjectAsync` (line 840, statement at line 852): ending every session of an account
     (ADR-ARCH-044 decision 5, TSK-9; the other account at a recovery's effect, ADR-ARCH-054
     decision 3);
   - excluded, because no unit of work of the identity host calls them: token `RevokeAsync` (line
     694) and `RevokeByApplicationIdAsync` (line 778); authorization `RevokeAsync` (line 685) and
     `RevokeByApplicationIdAsync` (line 775); authorization `DeleteAsync`, which opens a serializable
     transaction when none is active and deletes the authorization's tokens in bulk (line 152), then
     the authorization; application `DeleteAsync`, the same for an application's tokens and
     authorizations (`OpenIddictEntityFrameworkCoreApplicationStore.cs` lines 153 and 159). The host
     never deletes an application or an authorization: the prune and the revocations above do that
     work. Each excluded method is refused (decision 3), so a later use cannot run outside the order
     without an ADR.

2. **The order of (f) and (g) within a unit of work.** This amends ADR-ARCH-057 decision 5. A unit
   of work that waits for rows of (f) or (g):
   - takes every row of (f) it changes in one locking statement, in ascending order of identifier,
     before changing any; then every row of (g) it locks, its own session's included, in one
     statement, in ascending order of identifier, `for update`. A unit of work that changes a row of
     (g) therefore makes ADR-ARCH-057 decision 4's re-read of its session under that `for update`,
     stronger than `for share`, and no row is upgraded from `for share` to `for update`;
   - if it locks rows of (g) of more than one session, first holds the account's (e) row
     (ADR-ARCH-057 decision 5 already has ending sessions take (e) first, signing out included), so
     that two such units of work of one account never hold (g) rows at once.

   These locks stay as ADR-ARCH-057 decision 5 has them, single-row:
   - a redeem: one token. After it, that unit of work locks no other existing row of (f); the tokens
     it inserts are rows no other unit of work can hold;
   - the session re-read `for share` of a unit of work that changes no row of (g).

   A unit of work whose only lock on (g) is one row `for update`, taken last, needs no (e): the
   revocation of one authorization after a redeemed token or code is presented again (decision 8),
   after the (f) rows of the token endpoint's unit of work or as the only lock of a unit of work of
   its own; and the scheduler's revocation of an unredeemed authorization (ADR-ARCH-059 decision 4).
   While it holds that row it waits for nothing; before it, it holds only rows of (f), which no unit
   of work waits for while holding a row of (g), since every one takes (f) before (g). So it is in no
   cycle, even beside a unit of work of the same account that holds (g) rows of several sessions.

3. **Mechanism: the identity host's stores.** Token, authorization and application stores derived
   from OpenIddict 7.9.0's EF Core stores, registered with `ReplaceTokenStore`,
   `ReplaceAuthorizationStore` and `ReplaceApplicationStore` (`src/OpenIddict.Core/OpenIddictCoreBuilder.cs`).
   - **A locking statement** is the form PostgreSQL documents: a `select` with `order by id` and a
     locking clause that names the changed table only (`for ... of` its alias, so that a join reads
     the other table without locking it), returning the identifiers ("The Locking Clause": the
     result is sorted, then its rows are locked). The `update` or `delete` of exactly those
     identifiers (`where id = any(...)`) follows in the same transaction. That the locks are taken in
     ascending identifier is established by follow-up A's tests, as ADR-ARCH-057 decision 11 does for
     behaviour known from the source.
   - **Revocations.** Token `RevokeByAuthorizationIdAsync` and `RevokeBySubjectAsync`, with
     OpenIddict 7.9.0's selection, and a token method over a set of authorizations, lock
     `for no key update`: the lock an `update` that changes no key column takes (PostgreSQL 13.3.2).
     Authorization `RevokeBySubjectAsync`, and a method over a set of authorizations, lock
     `for update`: ADR-ARCH-057 decision 5's lock to revoke one.
   - **Pruning.** Token and authorization `PruneAsync`, with OpenIddict 7.9.0's selection: decision 4.
     This partly supersedes ADR-ARCH-053 decision 6 and ADR-ARCH-044 decision 7 ("with its own
     pruning"): the managers' `PruneAsync` stay the entry point and OpenIddict's selection is kept,
     but the statement is the identity host's.
   - **The excluded methods** of decision 1 throw.
   - **The record of decision 8** is kept by the host's token store.

4. **The pruning unit of work, over its whole transaction.**
   - **Its order.** `lock_timeout` set first (`OpenIddictPruning.cs`). Then (f): the token batches in
     turn, each of at most 1,000 rows, its rows locked
     `order by id limit 1000 for update of <alias> skip locked` and then deleted, every batch's
     locks held until the transaction ends. Then (g): the authorization batches likewise. Nothing
     after (g); no (e) row.
   - **The authorization batch deletes only what still has no token.** OpenIddict's selection takes
     authorizations with no token (`!authorization.Tokens.Any()`, authorization store lines 597 to
     603), read in the locking statement's snapshot. A token committed after that snapshot, before
     the statement locks its authorization, is not seen by it. So the `delete` of the locked
     identifiers keeps the condition: it deletes only those that still have no token, read again by
     the `delete` once their rows are locked. That re-check is enough once the row is locked: a row
     locked `for update` blocks any `SELECT FOR KEY SHARE` of it until the transaction ends
     (PostgreSQL 13.3.2), so a new token whose foreign key check takes that lock waits, and none can
     reference the authorization while the prune holds it. That a foreign key check takes
     `for key share` on the referenced row is not stated in the pages read (13.3.2, CREATE TABLE); it
     is established by follow-up A's test, as ADR-ARCH-057 decision 11 does for behaviour known from
     the source. If a 23503 `foreign_key_violation` on `fk_tokens__authorizations`
     (`0005__identity__create_store_tables.sql`, no `on delete` clause) happened anyway, it would be
     the prune's first failed statement: the whole run rolls back, the token phase's deletions
     included, and the next run takes the work.
   - **Its bound per run**, OpenIddict 7.9.0's (token store line 599, authorization store line 588):
     each phase ends at its first batch that locks no row, whether no row matches or every matching
     row is held by another transaction, or after 1,000 batches; so a run deletes at most 1,000,000
     tokens and 1,000,000 authorizations, and what remains waits for the next run.
   - **Why it is outside decision 2's rule.** Its batches are not in ascending order of one another,
     because a row skipped by one batch may be taken by a later one. But it never waits for a row of
     (f) or (g) (`skip locked`: "any selected rows that cannot be immediately locked are skipped"), and a
     deadlock is transactions each waiting for a lock the other holds (PostgreSQL 13.3.4), so on
     those rows it is in no cycle, however long it holds them.
   - **Its only waits** are those `skip locked` does not skip: table-level locks, and any lock
     PostgreSQL's check of `fk_tokens__authorizations` takes when an authorization is deleted
     (`0005__identity__create_store_tables.sql`). `lock_timeout` bounds each one ("applies separately
     to each lock acquisition attempt"). A request that meets a row the prune holds waits until the
     prune's transaction ends. That wait is bounded only by the prune's run, at most 1,000 batches a
     phase, each of its waits bounded by its `lock_timeout`: no unit of work of the identity host
     sets a `lock_timeout` of its own, only the pruning job does (`OpenIddictPruning.cs`). This is a
     known limit; bounding it, by a smaller cap per run, would fall to #356, which writes the
     prune's statements, and this ADR does not call for it.
   - **Its first failed statement ends it.** The host's loop catches nothing. The first statement
     that fails, a lock timeout (55P03 `lock_not_available`) or a deadlock (40P01
     `deadlock_detected`) included, leaves that phase's `PruneAsync` with its exception, and the job
     sends no further statement:
     - in the token phase, no further token batch runs and the authorization prune is not called
       (`OpenIddictPruning.RunAsync` calls the two in turn);
     - in the authorization phase, no further authorization batch runs.

     In both phases the unit of work rolls back with every batch of that run, the token phase's
     deletions included. The scheduler logs one error, and the next run takes the work again.
   - **This removes the loop on the aborted transaction.** OpenIddict 7.9.0's loop catches each
     iteration's non-fatal exception (`!OpenIddictHelpers.IsFatal`), collects it, and stops only on a
     batch that deletes nothing or after 1,000 iterations, then throws one `AggregateException`
     (token store lines 599 to 628 and 687; authorization store lines 588 to 616 and 678). After a
     first failure inside a transaction, every later statement fails, because PostgreSQL rejects
     queries in a failed transaction block "until block is ended" (protocol, ReadyForQuery,
     transaction status `E`) with 25P02 `in_failed_sql_transaction` (Appendix A). The code is drawn
     from both pages: the protocol states the rejection, Appendix A names the condition, and neither
     states both. So up to 999 more statements are sent, each rejected and collected.
   - **No lock statement runs before `PruneAsync`.** The pruning's locks are taken inside the host's
     `PruneAsync`, batch by batch, by each batch's own locking statement. So a lock timeout fails
     inside it, and leaves it at once: the loop on the aborted transaction does not remain.
   - **Until the host's stores replace OpenIddict's** (follow-up A), OpenIddict's loop runs; its cost
     stays as #348 accepted it: after a first failure, up to 999 statements of one round trip each,
     each rejected, collected in one `AggregateException` that the scheduler logs, then the
     rollback.

5. **Each unit of work, against decision 2** (the table #346's Done when asks for):

   | Unit of work | Its locks on (e), (f) and (g), in order |
   |---|---|
   | The pruning unit of work | Decision 4: (f) batches, then (g) batches, `skip locked`; the exception of decision 6 |
   | A redeemed token or code presented again: a refresh token beyond the leeway (ADR-ARCH-044 decision 3), an authorization code replayed within its lifetime or exchanged twice at once (decision 7) | In the token endpoint's unit of work: (f) the authorization's tokens in one statement (OpenIddict's call, through the host's store), or the code's row as OpenIddict redeems it; then (g) the authorization `for update`, to revoke it (decision 8). When that unit of work does not commit: (g) alone in a unit of work of its own |
   | Signing out of this session (TSK-10) | (e); (f) its tokens; (g) its authorization `for update`, the re-read included |
   | Ending every other session (TSK-10, a recovery's request) | (e); (f) the tokens of every session it ends, in one statement; (g) the authorizations it ends and its own, in one statement |
   | Ending every session (TSK-9) and a recovery's effect (its own sessions and, under (a), the other account's, ADR-ARCH-054 decision 3) | (a) for the effect; (e) ascending; (f) every token of every session it ends, in one statement (by subject when it is one account's every session); (g) likewise |
   | The scheduler's revocation of an unredeemed authorization (ADR-ARCH-059 decision 4) | One (g) row, unchanged |

6. **The one exception to "a deadlock is a defect"** (ADR-ARCH-057 decision 5), and its cost. A
   deadlock in a wait the pruning unit of work cannot skip (decision 4) aborts one of the two units
   of work, PostgreSQL choosing which: "difficult to predict and should not be relied upon" (13.3.4).
   - If it aborts the prune, the scheduler logs it and the next run does the work.
   - If it aborts a request, the person is answered 500, it is logged, and nothing of the request is
     committed. They are answered as their session then is when they retry.
   - If it aborts a redeemed token or code presented again, decision 8 applies.

   Every other deadlock involving (f) or (g) stays a defect.

7. **A replayed authorization code ends its session, within the code's lifetime.** This extends
   ADR-ARCH-044 decision 3 to the code, and ADR-ARCH-059 decision 4's code exchange, which places only
   an exchange that succeeds, to one rejected as a replay. OpenIddict revokes the authorization's
   tokens and keeps the authorization: "the authorization itself is not revoked to allow the legitimate
   client to start a new flow" (`ValidateTokenEntry`, line 1248). The identity service also revokes the
   authorization:
   - RFC 6749 §4.1.2: "If an authorization code is used more than once, the authorization server
     MUST deny the request and SHOULD revoke (when possible) all tokens previously issued based on
     that authorization code"; §10.5: the server "SHOULD attempt to revoke all access tokens already
     granted based on the compromised authorization code".
   - The access tokens are JWTs, signed and not stored for checking (ADR-ARCH-044 decision 1), which
     the API and the identity host refuse only through the session check (ADR-ARCH-043 decision 2,
     ADR-ARCH-057 decision 4). Revoking the authorization is the only way to revoke them, as
     ADR-ARCH-044 decision 3 already does for a reused refresh token.
   - OpenIddict's reason does not apply: each sign-in creates its own authorization (ADR-ARCH-044
     decision 2, ADR-ARCH-059 decision 4), so a new flow never needs the replayed one.

   **A code is used more than once within its lifetime** in two ways, and both end the session:
   - **The second exchange reads the code redeemed.** `ValidateTokenEntry` calls
     `RevokeByAuthorizationIdAsync` and rejects the request (lines 1250 to 1276).
   - **The second exchange reads the code before the first commits.** It passes `ValidateTokenEntry`.
     Then `RedeemTokenEntry` (`OpenIddictServerHandlers.cs`, lines 3075 to 3104) rejects an
     authorization code whose `TryRedeemAsync` returns false, and revokes nothing.
     `TryRedeemAsync` (`OpenIddictTokenManager.cs`, lines 908 to 945) returns false in two cases:
     - on a `ConcurrencyException` (event 6169), which the store raises from EF Core's
       `DbUpdateConcurrencyException` (`OpenIddictEntityFrameworkCoreTokenStore.cs`, `UpdateAsync`,
       lines 1198 to 1223);
     - on any other non-fatal exception (event 6170).

   **Only the concurrency conflict is a replay.** A concurrency conflict on an authorization code at
   the token endpoint means another transaction changed the code's row first: a second exchange of
   it, or a revocation of its session. Either way, ending the session is the outcome intended. The
   other failure (6170) is no evidence of a second use: it is the database or the store failing on
   one exchange. That unit of work commits nothing, so the code stays unredeemed and the client may
   exchange it again within its 5 minutes, which is not a replay. If the code is never exchanged,
   the scheduler revokes the authorization once the code has expired (ADR-ARCH-059 decision 4). A
   6170 on a code therefore ends no session; it is answered as a failed statement (decision 8).

   **A code presented again after its 5 minutes ends no session: a bounded exception.** OpenIddict
   refuses it as expired before it reads its entry. `ValidateExpirationDate`
   (`OpenIddictServerHandlers.Protection.cs`, line 951) is ordered at `ValidatePrincipal`'s order
   plus 1,000 (line 960); `ValidatePresenters`, `ValidateAudiences` and `ValidateProofOfPossession`
   follow it, each 1,000 after the one before (lines 1017, 1077 and 1137); `ValidateTokenEntry`
   (line 1212) comes after them (line 1230). The identity host does not disable token lifetime
   validation (`OpenIddictServer.cs`). So `RevokeByAuthorizationIdAsync` is not called and nothing
   is recorded. When both the token endpoint's unit of work and the unit of work of its own fail
   (decision 8), a replayed code's session may therefore stay active until it ends otherwise: its
   30 days (ADR-ARCH-044 decision 4), or the person ending every session (TSK-9). A reused refresh
   token is not limited this way: presenting it again within its lifetime, the session's own,
   retries the ending. The double failure is logged at Error level, naming the authorization.

8. **Ending the session after a redeemed token or a code is presented again, whatever happens to the
   revocation.** This completes ADR-ARCH-057 decision 5's placement for the reuse ("then (g) to
   revoke the authorization", in the same transaction), and applies it to the replay.

   OpenIddict catches any non-fatal exception of `RevokeByAuthorizationIdAsync`, logs event 6229 and
   rejects the request all the same (`ValidateTokenEntry`, lines 1258 to 1276). A deadlock or a lock
   timeout there is therefore neither a 500 nor an exception that reaches the host outside its store.
   And it leaves the transaction in the aborted state PostgreSQL gives a transaction block after an
   error (tutorial §3.4: "ROLLBACK TO is the only way to regain control of a transaction block that
   was put in aborted state by the system due to an error, short of rolling it back completely and
   starting again"). Hence:
   - **The trigger is a record, not an exception.** During a request to the token endpoint, the
     host's token store records the authorization's identifier in the request's scope in two cases:
     - when `RevokeByAuthorizationIdAsync` is called, before it runs its statement, and that the
       statement completed once it returns;
     - when updating an authorization code fails on a concurrency conflict, before the exception
       goes back to OpenIddict.

     It also records that a statement did not complete when updating an authorization code fails
     otherwise (6170).

     The token endpoint is the only endpoint the identity host enables where a code or a refresh
     token is validated (`OpenIddictServer.cs`: the authorization and token endpoints, each with its
     pass-through). Enabling the revocation or introspection endpoint would bring `ValidateTokenEntry`'s
     revocation outside this decision, and needs an ADR.
   - **In the token endpoint's own unit of work.** After OpenIddict has handled the request and
     before the commit, the middleware takes, for each recorded authorization, its (g) row
     `for update`, and revokes it if it is still valid. The chain's tokens and the authorization then
     commit together, or neither does. The answer is OpenIddict's rejection, in OAuth 2.0's format
     (RFC 6749 §5.2).
   - **That unit of work is never committed after a failure.** It is rolled back, never committed,
     when:
     - a recorded statement did not complete;
     - the authorization's statement fails;
     - the commit fails.

     After a failed statement, PostgreSQL rejects the authorization's statement with 25P02
     `in_failed_sql_transaction` (Appendix A; protocol, ReadyForQuery, status `E`: "queries will be
     rejected until block is ended"; the code drawn from both pages, decision 4). The middleware does
     not rely on that rejection alone, nor on what `COMMIT` does in a failed transaction block, which
     PostgreSQL 17's COMMIT page does not state: it rolls back whenever its record shows a statement
     that did not complete.
   - **Then, and only then, a unit of work of its own.** For each authorization recorded as a reuse
     or a replay, when the token endpoint's unit of work did not commit, the middleware runs a unit
     of work in a DI scope of its own, with its own context and transaction, so that nothing
     OpenIddict tracked in the failed one is saved. It takes the authorization's (g) row `for update`
     and revokes it if it is still valid. A revoked authorization ends the session for every check:
     a refresh (ADR-ARCH-044 decision 4, ADR-ARCH-057 decision 5) and the session check of both hosts
     (ADR-ARCH-043 decision 2, ADR-ARCH-057 decision 4).
   - **The answer after a failure** is 500, logged as an error, never silently (ADR-ARCH-057
     decision 5), whether the unit of work of its own ended the session or not.
   - **If that unit of work fails too,** the answer is 500, and the double failure is logged at
     Error level, naming the authorization. Nothing of the request committed, so the reused refresh
     token or the code is still redeemed. A reused refresh token presented again takes this path
     again; the session stays active until then, or until its 30 days end. A code does so only
     within its 5 minutes: after them it is refused as expired, and the session may stay active
     until its 30 days end (ADR-ARCH-044 decision 4) or the person ends every session (TSK-9), the
     bounded exception of decision 7. This narrows ADR-ARCH-044 decision 3 to a database that fails
     twice in one request.
   - **Which MicroKit unit of work carries this,** and its failure path in the middleware, is chosen
     by follow-up B (the root `CLAUDE.md`'s MicroKit rule).

9. **A session is ended by its authorization.** This changes the meaning of ADR-ARCH-044 decision 5
   ("its authorization and its tokens are revoked"). A revocation changes the tokens its statement
   locked. A token that a concurrent refresh commits while the revocation waits is outside that
   statement, and stays unrevoked. The session is still ended:
   - the unit of work then revokes the authorization (decision 5);
   - after that, the token is refused through the authorization by every check of decision 8;
   - the prune deletes it as a token of an authorization that is not valid.

   From this ADR, ADR-ARCH-044 decision 5 reads: the session's authorization is revoked, with the
   session's tokens that exist when the revocation locks them.

10. **Verification**, carried by the follow-up issues.
    - **A (the stores):**
      - each override changes the same rows as OpenIddict 7.9.0's statement, on rows in every state;
      - its locks are taken in ascending identifier, on the changed table only;
      - each excluded method throws;
      - the resolved token, authorization and application stores are the host's.
    - **A, on PostgreSQL, each ending without a deadlock:**
      - the pruning unit of work concurrent with a revocation by authorization, with one by subject,
        and with one over several sessions, over sessions that each have at least two old redeemed
        tokens both statements select: the revocation complete, the prune leaving the rows it skipped
        to a later run;
      - a revocation by authorization concurrent with one over several sessions of the same account;
      - a refresh committing a new token while a revocation of its session waits: that token left
        unrevoked, refused at the next refresh, and `identity.session_is_active` false.
    - **A, the prune's bound and its first failure:**
      - a phase stops after 1,000 batches, and at a batch that locks no row because every matching
        row is held by another transaction, leaving those rows to the next run;
      - a prune made to fail on a lock timeout in the token phase sends no further statement, never
        calls the authorization prune, rolls back and logs one error;
      - a prune made to fail in the authorization phase sends no further statement and rolls back,
        the token phase's deletions included, and logs one error;
      - a token committed to an authorization after the authorization batch's locking statement took
        its snapshot and before it locked that row: that authorization is not deleted, the rest of
        the batch is, and no 23503 is raised; a token inserted while the prune holds an
        authorization waits for the prune's transaction to end.
    - **A, decision 6's outcomes:** the prune made to fail with a deadlock (40P01) is rolled back,
      logged, and the next run prunes; a request made to fail with a deadlock against the prune is
      answered 500, logged, and commits nothing.
    - **A, the remarks:** A also updates `OpenIddictPruning.cs`'s remarks to cite this ADR.
    - **#274 (signing out, which it implements):** signing out concurrent with a request of the same
      session ends without a deadlock and with no lock upgrade.
    - **B (ending the session):**
      - a refresh token beyond the leeway, and a replayed code, each answered with OpenIddict's
        rejection, the tokens and the authorization revoked in one commit;
      - two concurrent exchanges of one code: one answered with tokens, the other refused, the
        authorization revoked, and `identity.session_is_active` false;
      - a code exchange whose update fails otherwise (6170): 500, nothing committed, no session
        ended, and the code exchangeable again;
      - the token statement made to fail inside OpenIddict's catch (event 6229), and the
        authorization's statement or the commit made to fail: each answered 500, the authorization
        revoked by the unit of work of its own, in a scope of its own, and
        `identity.session_is_active` false;
      - that unit of work made to fail too: 500, the double failure logged at Error level naming
        the authorization, the token still redeemed, and presenting it again within its lifetime
        ends the session; a code presented again after its 5 minutes is refused as expired and ends
        no session.

## Consequences
- The code changes are carried by two issues, which hold their links and their state:
  - follow-up A, #356: decisions 1 to 5 and 9, and decision 10's A part;
  - follow-up B, #357: decisions 7 and 8, and decision 10's B part;
  - #274, which implements signing out: decision 10's sign-out test.
- A comes before any unit of work that revokes tokens or authorizations (the code exchange, the
  refresh, the endings of sessions), so the prune never runs beside a revocation through
  OpenIddict's unordered statements.
- B comes before any client signs a person in, so no session exists while a failed revocation would
  be answered without a 500.
- An OpenIddict upgrade compares the overridden selections and `ValidateTokenEntry`,
  `RedeemTokenEntry` and `TryRedeemAsync` with the new version's, as ADR-ARCH-053's mapping test does
  for the schema.
- The pruning job keeps calling the managers. One failure rolls back the whole run's prune, which
  the next run repeats.
- The index and BP-002's `contract.md` record what this ADR changes in ADR-ARCH-044, ADR-ARCH-053,
  ADR-ARCH-057 and ADR-ARCH-059.

## Alternatives considered
- **Locking the rows first, then calling OpenIddict's statement unchanged.** Rejected: its new
  snapshot may lock rows committed after the first lock, outside the order.
- **One locking statement per session.** Rejected: the token identifiers of different sessions
  interleave.
- **An exception relying on the prune's `lock_timeout` alone.** Rejected: which transaction
  PostgreSQL aborts "should not be relied upon".
- **`DisableBulkOperations`.** Rejected: OpenIddict's row-by-row paths save without an ascending lock
  order.
- **A pruning of our own, replacing the managers.** Rejected: the managers and OpenIddict's selection
  are kept, and only the statement changes.
- **An advisory lock serializing the prune with every revocation.** Rejected: each revocation would
  wait for a whole batch, and it adds a new class to the order.
- **Serializable isolation.** Rejected: its failures need retries, which ADR-ARCH-057 decision 5
  forbids silently.
- **Revoking the authorization only in a unit of work of its own, after the token endpoint's has
  committed.** Rejected: one failure of that second unit of work would leave the session active,
  while the reused token, now revoked, no longer reaches the branch that ends it.
- **Detecting the revocation's failure from its exception.** Rejected: OpenIddict catches it.
- **Keeping the authorization valid on a replayed code, as OpenIddict does.** Rejected: the session
  check keeps accepting its access tokens.
- **A bounded exception for a second exchange racing the first.** Rejected: RFC 6749 §4.1.2 makes
  any second use a replay.
- **Going on with the prune after a failed batch, through a savepoint per batch.** Rejected: it adds a
  statement per batch, and the next run, a minute later, does the work.

## References
Read on 2026-12-05:
- OpenIddict, tag 7.9.0, commit 31893c74ca8d216a380de954171a3795f955dc96:
  - `src/OpenIddict.EntityFrameworkCore/Stores/OpenIddictEntityFrameworkCoreTokenStore.cs`,
    `OpenIddictEntityFrameworkCoreAuthorizationStore.cs` and
    `OpenIddictEntityFrameworkCoreApplicationStore.cs`;
  - `src/OpenIddict.Core/Managers/OpenIddictTokenManager.cs` and
    `OpenIddictAuthorizationManager.cs`;
  - `src/OpenIddict.Core/OpenIddictCoreBuilder.cs`;
  - `src/OpenIddict.Server/OpenIddictServerHandlers.Protection.cs` and
    `OpenIddictServerHandlers.cs`;
  - `shared/OpenIddict.Extensions/OpenIddictHelpers.cs` (`IsFatal`);
  - `Directory.Build.targets`.
- PostgreSQL 17, the major version of the tests' image (`apps/api/tests/PostgresImage.cs`,
  `postgres:17.6-bookworm`):
  - https://www.postgresql.org/docs/17/explicit-locking.html (13.3.2, 13.3.4);
  - https://www.postgresql.org/docs/17/sql-select.html ("The Locking Clause");
  - https://www.postgresql.org/docs/17/runtime-config-client.html (`lock_timeout`);
  - https://www.postgresql.org/docs/17/runtime-config-locks.html (`deadlock_timeout`);
  - https://www.postgresql.org/docs/17/tutorial-transactions.html (§3.4);
  - https://www.postgresql.org/docs/17/protocol-message-formats.html (ReadyForQuery);
  - https://www.postgresql.org/docs/17/errcodes-appendix.html (25P02, 40P01, 55P03);
  - https://www.postgresql.org/docs/17/sql-commit.html;
  - https://www.postgresql.org/docs/17/sql-createtable.html (`REFERENCES`).
- RFC 6749 §4.1.2 and §10.5.
- Repository: `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/Scheduling/OpenIddictPruning.cs`;
  `apps/api/src/hosts/SaasBtp.Identity/Server/OpenIddictUnitOfWorkMiddleware.cs`;
  `apps/api/src/hosts/SaasBtp.Identity/Server/OpenIddictServer.cs`;
  `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/IdentityModule.cs`;
  `apps/api/database/SaasBtp.Migrations/Scripts/0005__identity__create_store_tables.sql`.
