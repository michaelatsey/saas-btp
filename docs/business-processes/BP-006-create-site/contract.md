---
id: BP-006-contract
status: validated
validated_by: michaelatsey
validated_on: 2026-12-31
issue: 167
applies: [INV-SITE-01, INV-SITE-02, INV-SITE-03, INV-ACCESS-05, INV-ACCESS-09, INV-ACCESS-11, INV-ACCESS-12, INV-ACCESS-14, INV-ACCESS-18, ADR-ARCH-018, ADR-ARCH-027, ADR-ARCH-028, ADR-ARCH-031, ADR-ARCH-032, ADR-ARCH-033, ADR-ARCH-034, ADR-ARCH-038, ADR-ARCH-040, ADR-ARCH-043, ADR-ARCH-054, ADR-ARCH-059, ADR-ARCH-064, ADR-ARCH-070, ADR-ARCH-090, ADR-ARCH-093, ADR-ARCH-095, ADR-ARCH-096, ADR-ARCH-098, naming.md#aggregate-identifiers, sql.md#keys, sql.md#rls, sql.md#audit--lifecycle]
---

# BP-006 — Contract

What creating a site introduces in software, and what guarantees each invariant and scenario of
`process.md` and `acceptance.md` in production. Rules are referenced by identifier, never restated.
ADR-ARCH-032 applies except its §2 call path and its §4 creation order, which ADR-ARCH-033 replaces.

**What is not built yet is an open sub-issue of BP-006.** Every element below is new unless its path is given, and every proof of
§7 is to be written by the sub-issue that builds what it proves. "The design" is the record of #167:
https://github.com/michaelatsey/saas-btp/issues/167#issuecomment-8209703938.

## 1. Owner and boundary

| Element | Owner |
|---|---|
| The site, the record of who sent a reference, the warning about a name | A new module, Site, in `apps/api/src/modules/Site/`, with the `site` schema and the projects of ADR-ARCH-034 decision 1 |
| Roles, what they allow, the question of a permission, the lock on a person's rights | Access (ADR-ARCH-095 sections 1, 2 and 5; ADR-ARCH-096 decision 1) |
| The creation before it gives a site: its name, its place, its reference, its confirmation | The open page of the web application (§6). The server keeps nothing of a creation that gave no site |

- **The site** is an aggregate root on MicroKit.Domain's `AuditableAggregateRoot`, with an identifier type of its own.
  It holds its workspace, its name and its state. Its creator is `created_by` and its date `created_at`
  (`sql.md`, Audit / lifecycle), set by the domain from the signed-in subject and an injected clock.
- The state is a closed set with one token today, `in_progress`, « En cours ». The domain says which states count as
  active (INV-SITE-02). #615 adds the others.
- No soft delete: no process removes a site (BP006-R15).
- TSK-2 is one unit of work of Site, on MicroKit's `EfUnitOfWork`. It writes in no other module, and publishes no
  integration event: no consumer needs one (ADR-ARCH-032 decision 1).
- Site references a workspace by its identifier, without a foreign key (ADR-ARCH-033).
- The host gives the module the caller's subject, their session and the re-check of ADR-ARCH-054 decision 4, as it does for
  Access (`apps/api/src/hosts/SaasBtp.Api/Program.cs`).

## 2. Interface

Under `/api/v1` (ADR-ARCH-018), each operation requires an authenticated caller, and appears in the
committed `apps/api/openapi/v1.json`.

**The identity level** of BP006-D1 is asked by the creation alone, as by the founding: the API accepts only a recent
token (ADR-ARCH-038 decision 6, which ADR-ARCH-043 decision 1 keeps), through the policy that the host has already
(`apps/api/src/hosts/SaasBtp.Api/Authentication/RecentToken.cs`), and reads the level from it (ADR-ARCH-038
decision 7). Every signed-in person meets that level (BP002-R4): nobody is asked for a second proof. The reads accept a
token for its whole life.

**A site**, wherever it is answered: `id`, `workspaceId`, `name`, `state`, `createdAt` (an instant in
UTC) and `isCreatedByMe`, true for its creator only. No answer holds an identifier, a phone number or an
e-mail address of the creator.

### Create a site — `POST /api/v1/sites`

Body: `siteId` (the reference, a UUIDv7 made by the client before the first sending), `workspaceId`,
`name`, and, optional, `confirmedName`. Properties the operation does not define are ignored: a creator or a
date named in the body has no effect (INV-SITE-03).

| Status | When | Body |
|---|---|---|
| 201 | The site is created by this request | The site; `Location` names it |
| 200 | The reference is one that the caller sent, its site exists and they read it | The site as it is; nothing of the request is compared with it |
| 409, `reference-in-use` | Another person sent the reference, and the caller takes part in `workspaceId` | Only that the reference is in use |
| 409, `same-name` | The caller reads sites of this name in `workspaceId`, and did not confirm it | `sites`, as ADR-ARCH-096 decision 2 says |
| 422 | `siteId` is a UUID that is not version 7; the name is missing or too long (BP006-R4) | The field at fault, `siteId` or `name`, with one fixed message each (ADR-ARCH-040 decision 4) |
| 403, `permission-required` | The caller takes part in `workspaceId` and may not create a site there | Only that their role does not allow it |
| 403, without that `type` | The token does not state the level: no signed-in person gets it | That of ADR-ARCH-040 decision 5 |
| 404 | The caller does not take part in `workspaceId`; or §3 says so for a site that they no longer read | None |
| 400 | The body cannot be read or bound, `siteId` or `workspaceId` not being a UUID included | None |
| 401 | No caller, a token the API rejects or older than the bound of ADR-ARCH-038 decision 6, or a session that ended (ADR-ARCH-054 decision 4) | None |
| 500 | Any other failure, rights that cannot be established included. It does not say that nothing was created (§4) | None, and no word about the role |

The checks run in this order: the token (401), the body and the version of `siteId` (400, 422), the level (403), then the unit
of work of §3.

- **The name** is measured and kept as BP-001 `contract.md` §2 says of a company's name. The rule is written again in
  Site's domain, since no module references another (ADR-ARCH-034 decision 4).
- **The same name** (BP006-R7) is decided on a key made for the comparison and never stored: canonical decomposition,
  non-spacing marks and all white space removed, case ignored, then ordinal equality. Hyphens, apostrophes and « œ »
  against « oe » keep two names apart.
- **`confirmedName`** counts only when, once trimmed, it is exactly the trimmed `name`; the names are then not compared
  with those of other sites. Any other value is as if it were absent. The server keeps no confirmation.
- **The limit of a subscription** has its place in this operation, the one way in for every creation (BP006-R14,
  ADR-ARCH-095 section 8): after the permission, before the write, with a `type` of its own. Nothing of it is built.

### List the sites I read — `GET /api/v1/sites`

200 with every site that the caller reads, in all their workspaces, whatever its state, the most recent first. The answer is an
object whose one property today, `sites`, holds the list, so that paging can be added without breaking the contract. No filter,
no pagination today. The select policy alone decides what is in it. An empty list means that there is none; a failure
is a 500, never an empty list.

### Read a site — `GET /api/v1/sites/{id}`

200 with the site when the caller reads it; 404 without a body otherwise, whether or not it exists.

### List the workspaces I can enter — `GET /api/v1/workspaces`, changed

Each workspace gains `permissions`, an optional list of the tokens asked of a workspace that the caller holds there
(ADR-ARCH-095 section 5, Screens). Today that is `create_site` or nothing. When the permissions cannot be read and
the workspaces can, the list is answered without `permissions`. It also gains `createdAt`, optional: the instant at which the
workspace was created, in UTC. The rest of the operation is
BP-001 `contract.md` §2's.

## 3. One creation, one site

Choice D1 of the design. Two tables beside `site.sites` hold what a repetition needs. Their rows are written with the
site and never change:

| Table | Holds | Why apart |
|---|---|---|
| `site.creation_receipts` | The reference, `site_id`, its primary key; who sent it, `created_by` | Its author reads it for ever, so it holds nothing of a workspace |
| `site.creation_scopes` | `site_id`, its primary key; `created_by`; `workspace_id` | Read by its author only while they take part in the workspace |

Deferred foreign keys tie each of them to `site.sites`, both ways, on every column they share: none of the three rows
is ever committed without the two others. `sql.md`, Keys, names both tables, with the delivery that creates them.

The unit of work, once the session is checked, runs in this order. `workspaceId` is the one sent.

1. Take the lock on the caller's rights: `select site.hold_rights()`, alone in its statement (§4). A caller without a profile: 404.
2. Read the caller's receipt of `siteId`. None: go to 5.
3. Read its scope. None visible: 404, whatever `workspaceId` is.
4. Read the site. Read: 200. Not read: 404 when the caller does not take part in `workspaceId`; 403 when they do
   and may not create a site there; otherwise 404. The log alone says why; the caller gets no new reference.
5. The caller does not take part in `workspaceId`: 404.
6. Insert the receipt, doing nothing on a conflict. Nothing inserted: read the caller's receipt again, in a new
   statement. Found: go to 3. Not found: 409 `reference-in-use`.
7. The caller may not create a site in `workspaceId`: 403.
8. The name is missing or too long: 422.
9. Without a confirmation: read identifier, name and date of every site of the workspace through the select policy, in one
   statement that does not carry the name sent, and compare in memory. A match: 409 `same-name`.
10. Insert the scope, then the site, reading neither back. Commit: 201.

Each 403, 404, 409 and 422 of this order is answered once the transaction is rolled back, and leaves nothing written. A 200
writes nothing. A failure is §4's.

## 4. Failure, retry and concurrency

- **Failure.** The three rows commit together or not at all. A failure before the commit is rolled back. A failure during the
  commit, or after it while the answer is made or sent, can leave the three rows committed although the caller got a 500 or
  nothing. The same reference, sent again, settles it, in the order of §3: 200 if they are there and the person reads the site; if they are not, 201, or the
  refusal that §3 gives at that moment.
- **The same creation twice, or at once.** The second insert of the receipt waits for the first transaction to end, then
  goes on from step 3 if it was committed, or creates the site if it was not. Both sendings get the same site.
- **A right withdrawn meanwhile.** ADR-ARCH-096 decision 1: the creation holds the lock from step 1 to its commit, and a
  withdrawal takes it exclusively. A withdrawal committed first gives the 403 or the 404 of §3. A site committed first
  stays, with its creator and its date.
- **The policy asks again.** The insert policies of §5 ask for the permission in the write itself, so a forgotten question in
  the handler writes nothing.
- **Two creations of one name at the same moment.** No key is unique on a name. When neither is committed as the other reads
  the names, neither person is warned; when one is, the other is warned and may confirm. Both sites can exist (BP006-R6).
- **A hidden site of the same name** changes neither the answer nor any statement: the read of step 9 does not depend on
  the name sent.
- **A lost answer.** The client sends the same body again. No server retries by itself.
- **Isolation.** Steps 1 and 6 rest on Read Committed, where each statement sees what was committed before it. The provider
  refuses a higher level on a context that re-checks its session
  (`libraries/MicroKit.Persistence/src/MicroKit.Persistence.EntityFrameworkCore.PostgreSql/Transactions/SubjectTransactionInterceptor.cs`).

## 5. Security guarantees

- Subject, transaction scope and trust boundary: ADR-ARCH-032 decision 3 and ADR-ARCH-033 decision 4. The body names no
  person that counts.
- Policies for `saasbtp_api` in the `site` schema. Every table enables and forces row level security (`sql.md`, RLS). A
  command not listed has no policy, and is refused: nothing changes or removes a row.

  | Table | Insert admits | Select admits |
  |---|---|---|
  | sites | a row whose `created_by` is the subject, in a workspace where `site.may_in_workspace` gives them `create_site` | `site.may_read_site(workspace_id, id)` |
  | creation_scopes | as sites | a row whose `created_by` is the subject, in a workspace where `site.may_act_in` is true |
  | creation_receipts | a row whose `created_by` is the subject | the subject's own rows |

- **Functions of `site`**, each `security invoker` and granted to `saasbtp_api` only: `site.may_act_in`,
  `site.may_in_workspace`, `site.may_read_site` and `site.hold_rights`. They are the module's only dependencies on Access in
  the database. `site.may_read_site` is `access.may_act_in` of the workspace until #609 changes its body, and nothing else.
- **In Access**: `access.roles` and `access.role_permissions`, with the four offered roles and their `create_site` rows
  (ADR-ARCH-095 section 2), written by a script that runs under a policy for `saasbtp_migrator` limited to the offered
  roles and checks how many rows it wrote. Any subject reads the offered roles; no API role writes them. Each table has
  an `id`, and a unique key on what identifies a row.
- `access.may_in_workspace` finds one role only for now, Owner, through the current ownership (INV-ACCESS-12). The
  roles given to other people come with #164. It is false without a subject, without a current access, for an unknown
  token and for a token asked at another level.
- **The application is not a right.** BP006-D2 says what the product offers. The field application keeps it: it has no way to
  create a site. The API does not tell the applications apart. It decides on the person's permission alone, which is the same
  from either, so a token of the field application gives nobody more than their own rights.
- What a refusal reveals: §2. A 404 is the same whatever its cause. `reference-in-use` is said to someone who takes
  part in the workspace they named, whether or not they read the site (BP006-R9, INV-ACCESS-09).
- `sql.md` (RLS) and `.claude-context/context/architecture/architecture.md` section 2 are brought up to date by the delivery that writes these policies
  (ADR-ARCH-095, Consequences). `sql.md` (RLS) then also names the receipt, whose policies are limited to the subject's own rows and to no
  workspace (choice D1 of the design).

## 6. The web application's part

BP-006 is offered on the web application alone (BP006-D2, §5), in `apps/web/`. ADR-ARCH-064 gives the session, the cookie
and the CSRF header; ADR-ARCH-070 where a file goes; ADR-ARCH-093 the sizes.

### Its server

| Route | Carries | Does |
|---|---|---|
| `POST /bff/sites` | The session's digest; the body of §2 | Compares the digest with the session of the cookie. Different: 412, nothing sent. Otherwise refreshes the token for this sending and sends it, as ADR-ARCH-090 point 6 says, but for an API's 401 (below), and relays the API's answer |
| `GET /bff/sites/session` | Nothing | Has the API check the session, by a read with the session's token: `GET /api/v1/workspaces` or, when that read fails, `GET /api/v1/sites`. Once the API accepted one of them, reads the session in the server's own store again: still there, 200 with the digest, nothing being awaited between that read and the answer. 401 when nobody is signed in, when that last read finds no session, or when the session ended (below), from another device included; no other failure gives it. 503, no answer to the check, in every other case |

- **A 401 of the API**, to a creation or to a check, does not say that the session ended (ADR-ARCH-096 decision 4): the API gives it
  also to a token that it refuses for another reason. The server then asks for one more refresh, under the session's lease, and writes
  the tokens that it gets (`apps/web/src/server/bff/refresh.ts`). Refused: the session is over, and the page gets 401. Any other
  outcome: 503. For a creation, this fits in what is left of the route's 31 s: with no time for it, 503 without asking. The creation is not
  sent a second time.
- `/bff/api/*` refuses `POST sites`, as it does the founding's (ADR-ARCH-096 decision 4, which extends ADR-ARCH-064 decision 7;
  `apps/web/src/server/bff/forward.ts`).
- The digest is ADR-ARCH-096 decision 3's. The read that opens the form gives it too.
- Sites and workspaces are read by the server for each page as `readWorkspaces` does
  (`apps/web/src/server/data/found-company.ts`): a read that failed is told apart from an empty one and from a session
  that ended. What that function returns today does not identify a workspace: these pages need, for each one, its
  identifier, its company's identifier and name, and its `permissions`, joined by identifier and never by name.

### « Chantiers », and the page of a site

The addresses are in English and the words shown in French (ADR-ARCH-098 section 5): `/companies/{companyId}/sites` for « Chantiers »,
`/companies/{companyId}/sites/new` for the form, `/companies/{companyId}/sites/{siteId}` for one site. The first takes the place of
`/chantiers`, the address that « Chantiers » has in the menu today, which is not redirected and answers 404 (#619). « Nouveau
chantier », in the site header, leads to the form of the company entered.

- « Chantiers » shows the sites of the list whose workspace belongs to the company of the address, each with its name and
  the day and time of its creation in the time zone of the browser. The web application's server makes that choice, from the workspaces it
  has just read, before it answers: the page receives no site of another company, except when the workspaces could not be read (below).
- **Another company.** A site opened under a company that is not its own gets the text and the status of a site that does not exist, even when the
  person reads both, once the workspaces were read. The page does not name the right company and redirects nowhere. A company that is not the person's gets the
  same (ADR-ARCH-098 section 6).
- When two companies of a person have the same name, the name of their workspace is shown beside it wherever the two must be told
  apart; when these are the same too, the date of creation is added, « Créée le 30/12/2026 à 14:05 », in the browser's time
  zone, without the word « espace ». When they still coincide, or when that name or that date is missing, « Réf. » and the last 8
  characters of the company's identifier are shown, or the whole identifier when those coincide too. One function makes this label
  (ADR-ARCH-098 section 2).
- **A part that could not be read** hides nothing else. The sites, the workspaces and each company are read apart. Without the
  workspaces, « Chantiers » shows every site that was read, those of each workspace together, with a sentence saying that it cannot tell which ones
  belong to this company, and the page of a site shows it, saying that its company could not be verified. Without the company's name
  alone, its sites are shown under the name of its workspace, with a sentence saying that the name of the company could not be read. The product's layout, which today replaces a page when the
  workspaces could not be read (`apps/web/src/features/found-company/company-home.tsx`), lets these pages through. A failed read of
  the workspaces never hides sites that were read.
- Creating is offered, here and in the site header, only when the `permissions` of the workspace of the company entered, just read, hold
  `create_site` and that company's name was read, since the creation always shows it (BP006-R5). `permissions` that are absent, a token that is
  not known and a read that failed offer nothing. A form whose company's name is not known sends nothing.
- The page of a site shows its name, « En cours », and its date, with « par vous » when `isCreatedByMe` is true. A 404 has
  one text, whatever its cause.
- The entry « Chantiers » of `apps/web/src/components/menu-entries.ts` becomes ready, and no longer announces what no process
  gives a site.
- Names are shown through `apps/web/src/components/fresh-names.tsx`, from a `no-store` read made since the person arrived or came back.

### The form of a creation

- **The reference** is made in the browser as the form opens, a UUIDv7. It changes only after `reference-in-use`,
  or for a new creation.
- **What was typed**, the workspace, the reference and the confirmation are in the page's memory alone: no storage, address,
  `name` attribute or log. They are gone when the person leaves the page, when the creation gave its site, at a sign-out, at a 401 or a
  412, and when a check finds another session or none.
- **The place.** The site goes to the workspace of the company of the address. The page shows the label of that company and asks
  nothing, whatever the number of the person's companies. The company and the workspace are those of the read that opened the form, and
  nothing changes them afterwards: neither another page, nor a change of company, which gives the hidden page the parameters of the new address
  (ADR-ARCH-098 section 8). BP-007 says how a workspace is chosen in a company that has several.
- **Sending** follows a press of the button, one sending at a time, never by itself (BP006-D3). The page stops
  waiting after 35 s; the server's route ends within the 31 s of ADR-ARCH-090 point 6.
- **Without a connection**, when the browser says so at the press, nothing leaves the page, which says: « Pas de connexion. Créer un
  chantier demande Internet : réessayez une fois connecté. Ce que vous avez écrit reste ici tant que cette page est ouverte. » It
  adds that nothing was created (BP006-AC-11), unless an earlier sending of this creation was left without an answer: the result
  is then still not known (BP006-R11). A sending that left and failed is one without an answer.
- **From the press of the button until the answer**, the name and the confirmation cannot be changed, and what is sent
  is what the page shows. A 422 on the name, a 409 or a refusal lets the name be changed again, as the table says,
  only if no earlier sending of this creation was left without an answer. A 409 `same-name` lets the person confirm in every
  case.
- **An answer that did not come**, or a 5xx: the result is not known. From then on, for this creation, the name
  stays locked, only sending again or leaving is offered until an answer comes, and no later
  answer nor loss of connection makes the page say that nothing was created.

| Answer | The page |
|---|---|
| 201 | Opens the page of the site, under the company of the workspace that the answer names |
| 200 | The same. When the name differs from the one sent, or the workspace, says that this creation had already given this site. The address is never made from the company of the form when the answer names another workspace: the company is then the one that a read of the workspaces gives for it. When that read fails, or does not hold it, the page stays, says that this creation had already given a site whose company could not be verified, and offers to read again; it sends nothing and opens no page |
| 409 `same-name` | Shows the sites with their dates, and offers to open one, to confirm, to change the name unless it is locked, or to leave. Opening one says that it existed already |
| 409 `reference-in-use` | Makes a new reference, keeps the name and its confirmation, and lets the person send again |
| 422 on `name` | Says whether the name is missing or too long, from its own measure (`apps/web/src/lib/declared-name.ts`), and keeps what was typed |
| 403 `permission-required` | Says that their role does not allow creating a site there, and never speaks of a subscription |
| 404 | One text for every cause: no site can be created there from this page, with a link to `/account/companies`, where the person finds the companies that they may still enter. No new sending is offered |
| Any other 4xx, a 422 on `siteId` or a 403 of another kind included | Says that the creation could not be made, for a technical reason, never for a role, and offers to leave |
| 401, 412 | Erases the creation. After a 401, asks the person to sign in again; after a 412, reads again who is signed in |

- **Confirming** sends the name confirmed with each sending. Changing the name drops the confirmation.
- **Leaving.** The form says beforehand that leaving the page erases what was typed; going to another company is leaving, Back included, and nothing typed
  is carried there. While a sending is under way or once one had no answer, the page already says that the site may still
  appear in the list, so that a person who leaves in any way has read it. Nothing calls the creation cancelled.

### Several people on one browser

ADR-ARCH-096 decision 3: the rules of ADR-ARCH-090 point 2 for a change of person apply to every page that
shows a site or the form, comparing the session's digest and not the account's.

- A check is `GET /bff/sites/session`, and nothing else is one. A newer message or change of visibility makes an earlier check void.
- The sites come with the digest of the session that they were read under. The page shows them once a check begun since it opened, or came
  back into view, was answered with that same session, whatever became of the workspaces. The check may run beside the read.
- The page hides the names when it is no longer visible, or when it hears that another page opened or that somebody signed out.
  It shows them again only after a check begun since then. While it stays visible, it checks every 30 s.
- **An answer to a creation**, the sites of a `same-name` included, is held until a check begun after it arrived was answered with
  the session that sent it, and is shown if the page noticed no newer message nor change of visibility since. The limit is the one
  that the maintainer accepts (ADR-ARCH-096 decision 3; their comment on #167:
  https://github.com/michaelatsey/saas-btp/issues/167#issuecomment-8210596727): when somebody
  else signs in after the server answered that check, and the page missed the message, that answer may be seen until the next answered check, like what was already on the screen. An
  answer held while the check has no answer is a result not known.
- Nothing is ever sent under the second person: the server compares the digest at each sending.
- The same session: shown. Another one, or none: what was typed is erased, and the sites are read again for whoever is signed in.
- No answer to a check: a page that came back into view keeps the names hidden and what was typed in memory. One that stayed
  in view keeps them visible when the browser has Broadcast Channel, and hides them otherwise.
- The announcements between pages are those of #601.

## 7. Guarantors

Test names carry the identifier as `issues-convention.md` §12 states. "Domain", "Features" and "Integration" are the
Site module's `SaasBtp.Site.Domain.Tests`, `SaasBtp.Site.Features.Tests` and `SaasBtp.Site.Adapters.IntegrationTests`
(ADR-ARCH-034 decision 6), the last on the pinned PostgreSQL image, as `saasbtp_api`. "Access" is
`SaasBtp.Access.Adapters.IntegrationTests`. "Host" is `SaasBtp.Api.IntegrationTests`. "Web" is the unit, server and
browser tests of `apps/web`.

Three things do not exist yet, and a test makes them in its own database, the unit of work and the policies of Site unchanged:

- a person other than the founder who takes part in the workspace: rows written by the test's administrator;
- a second person who may create a site there: a body of `site.may_in_workspace` that also admits the people whom the test
  lists. #164 proves the same scenarios again with roles that are really given;
- a site hidden from someone who takes part: a body of `site.may_read_site` that hides the sites the test lists. #609 proves
  the same scenarios again with its own.

### Invariants

| Invariant | Guarantor in production | Proof |
|---|---|---|
| INV-SITE-01 | `workspace_id` never null, no update policy on `site.sites` | Integration |
| INV-SITE-02 | The domain creates the site `in_progress`, which counts as active; the `CHECK` on the token | Domain, Integration |
| INV-SITE-03 | The creator from the subject and the date from the clock (§1); the insert policy on `created_by`; no update policy | Domain, Integration |
| INV-ACCESS-05 | `access.may_in_workspace` requires a current access beside the role | Access, Integration |
| INV-ACCESS-09 | The refusals of §2 and §3; the policies of §5 | Integration, Host |
| INV-ACCESS-11 | The recent token and the level it states (§2), the session re-check | Host: a token at the bound and one past it, a token without the level; Web: an old token of a live session refreshed for the sending, without a word to the person |
| INV-ACCESS-12 | `access.may_in_workspace` reads the current ownership and Owner's rows | Access: a founder from before the migration that writes the offered roles, one whose founding overlaps it, committed before and after it, and one from after it, each holding `create_site` with nothing to set; an ownership that no organization references gives nothing |
| INV-ACCESS-14 | The question of step 7, the insert policies, the lock (§4) | Access, Integration |
| INV-ACCESS-18 | The select policy through `site.may_read_site`, the one place that #609 changes | Integration |

### Scenarios

| Scenario | Guarantor in production | Proof |
|---|---|---|
| BP006-AC-01 | The unit of work of §3; Owner through the ownership (§5); the pages of §6 | Integration, Access (a founder from before the roles), Web |
| BP006-AC-02 | A reference for each creation (§6); no update policy | Integration, Web |
| BP006-AC-03 | The list and the read of §2; the pages of §6 | Integration, Web |
| BP006-AC-04 | `isCreatedByMe`, and no other word on the creator (§2) | Integration, Host (the whole body, for the creator and for another reader), Web |
| BP006-AC-05 | A failed read told apart from an empty one (§6); `permissions` absent when not read (§2) | Host; Web, on the built server: the sites not read; the workspaces not read and the sites read, which are shown on a page just opened and on one that came back into view, the check answered 200; neither read, no answer to the check; one company not read; `permissions` absent |
| BP006-AC-06 | The list across workspaces (§2); the company of the address, the server's choice of its sites and the place held by the page (§6) | Integration; Web, two companies: each « Chantiers » with its own sites alone, in what the page receives too; the creation in the company entered, while another window opens the other; a name typed, then a change of company and Back, no name left; a site under the wrong company, answered as one that does not exist; the workspaces not read, every site that was read shown and creating not offered, the page of a site under either company shown too, its company said not verified; a company whose name was not read, its sites under its workspace's name and creating not offered; two companies of the same name, then of the same workspace's name, of the same minute, and without a date, then with identifiers whose last 8 characters are the same: two labels that differ each time |
| BP006-AC-07 | The measure of §2, in the domain and in the page | Domain (limits in Unicode scalar values, white space around), Features (nothing written), Host (422 and field), Web |
| BP006-AC-08 | Step 9 of §3; the confirmation (§2); the page (§6) | Domain (the comparison), Integration (nothing written without a confirmation), Web (the confirmation kept after a lost answer and a new reference, dropped when the name changes) |
| BP006-AC-09 | The read of step 9 through the select policy, without the name | Integration: the same readable sites, with and without a hidden site of this name, in the same workspace and in another: same answer, same statements, and no difference of time that follows the hidden name, measured over repeated creations against a hidden name that does not match |
| BP006-AC-10 | No unique key on a name (§4) | Integration, two people of the same workspace: both read the names before either commits, and neither is warned; one commits before the other reads, who is warned then confirms. Two sites each time, each with its creator |
| BP006-AC-11 | The page sends nothing without a connection, nor by itself, and its words (§6) | Web: the press without a connection, first with nothing sent before, then after a sending without an answer, which is not told that nothing was created; the connection back, nothing sent before a press |
| BP006-AC-12 | The replay of §3; the result not known (§6) | Integration, a creation committed whose answer is lost, then sent again; Web, with a sending held open: the name and the confirmation locked during it, the name still locked once it had no answer, a `same-name` that comes after a lost answer then confirmed |
| BP006-AC-13 | The primary key of `site.creation_receipts` and step 6 of §3 | Integration, two sendings at once |
| BP006-AC-14 | What leaving erases and says (§6); a reference for each creation | Integration, Web |
| BP006-AC-15 | Step 4 of §3, before anything sent is read; no update policy | Integration, with another name, an invalid one, another workspace, and the right to create withdrawn; Web: the site given back opens under the company of its own workspace when it is not the one sent, and no page opens when that company cannot be read |
| BP006-AC-16 | The session re-check (401); the digest of the session, and the refresh after an API's 401 (§6) | Host; Web, on the built server: a session ended before the sending, and one ended between the refresh and the API's check, each asked to sign in again; an API's 401 while the session lives (a token refused for its age, and one issued ahead of the API's clock), and one whose second refresh has no answer, each a result not known, with what was typed still there, for a creation and for a check; one creation sent each time |
| BP006-AC-17 | The digest compared by the server; the check between pages (§6); the select policy | Web, two people: windows side by side, a page hidden then visible; a page that missed every message and receives a late 201, 200 and 409 that names sites, none shown when the second person signed in before the check was answered, and hidden by the next answered check when they signed in after; the API's read of a check held open while the second person signs in, every message lost, then let go: neither an answer nor a site is shown; no sending under the second person in either case; a session ended from another device, then the page seen again; the same person signed in again, who finds no name typed; the second person's « Chantiers », in a company that both take part in, with the sites of that company that they read themselves. Integration (the list of the API, across the workspaces of the person) |
| BP006-AC-18 | Step 7 of §3, 403; the offer of §6 | Integration (an access with no role that allows it), Host (the body), Web |
| BP006-AC-19 | A failure to take the lock or to ask gives 500 (§2) | Integration, with the question made to fail; Host (no body) |
| BP006-AC-20 | Step 5 of §3, 404; the page's answer to it (§6) | Integration: an owner without an access, a member without one, a stranger, a workspace that does not exist; Host (the same answer); Web: a creation answered 404 once the access was withdrawn, the one text, the link to `/account/companies`, and no way to send again |
| BP006-AC-21 | The lock of §4; the insert policies | Integration, with a withdrawal and a creation held open in both orders, for an access that ends and for a role that no longer allows the act |
| BP006-AC-22 | Steps 3 and 4 of §3; the policies of the receipt and of the scope | Integration: an access ended, with the same workspace and another one sent; a site hidden from an author who still takes part, with and without the permission |
| BP006-AC-23 | Nothing of the body names a creator or a date (§2) | Integration, Host (a body that carries them) |
| BP006-AC-24 | Step 6 of §3; the 404 of a read | Integration, for a site hidden and for a site read; Host; Web (a new reference, then the site) |
| BP006-AC-25 | Authentication of the API host; the web server without a session | Host, Web |

### Checks of the two designs

A sub-issue takes a check with the line `Implements design: ...` (ADR-ORG-017).

| Check | Proven by |
|---|---|
| ADR-ARCH-095 V1, V8 | Access: `create_site` asked of a workspace; an unknown token; the permission taken out of Owner's rows and refused to the owner |
| ADR-ARCH-095 V6 | The proofs of INV-ACCESS-12 |
| ADR-ARCH-095 V10 | Host: the 404 and the 403 of BP006-AC-18, BP006-AC-20 and BP006-AC-24 |
| ADR-ARCH-095 V11 | Access: `permissions` equal to what `access.may_in_workspace` answers, on the same data; Web: absent, unknown and failed |
| ADR-ARCH-095 V12 | Access and Integration, on the catalogue: the functions of §5, their grants, no policy of a table that the question reads calling it; Integration: the time of a list and of a creation with 1,000 sites, given in the pull request and compared with the 100 ms of §9 |
| ADR-ARCH-095 V17 | Access: the founders of INV-ACCESS-12; Web: neither « espace » nor « espace de travail » with one workspace; the first site created on staging by the founder |
| Design V1 to V4 | Integration: the three rows missing or different, each refused at commit; what an author, a former participant and another person read of the two records; BP006-AC-13, BP006-AC-15, BP006-AC-22 and BP006-AC-24; `site.may_read_site` changed alone |
| Design V5 to V8 | Access and Integration: BP006-AC-21, a change of what a role allows included; a profile created during a creation that found none; two withdrawals of the same people in opposite orders, with an author whose key comes after a target's; two profiles with one key, taken once; the grants |
| Design V9 to V12 | Domain, Integration, Host and Web: BP006-AC-07 to BP006-AC-10; case pairs that an upper case alone misses, « ß » and « ẞ » included; the two 409 in the OpenAPI document; at most ten sites, the most recent. The part of V10 that needs the real predicate, its times and the 100 ms, is #609's |

`MappingMatchesMigratedSchema` (ADR-ARCH-033 decision 3) and `PoliciesCoverEveryCommandTheApiUses`, on the tables and
policies of §5, are written for Site as they are for Access. The architecture tests of
`apps/api/tests/SaasBtp.Architecture.Tests` apply to the module without a change to a rule.

## 8. Order of delivery that the guarantees impose

- The announcements of #601 exist before a page shows a site, on staging too.
- #609 is settled before anyone but a founder takes part in a workspace (ADR-ARCH-095 section 9).

## 9. Open points

- **The coordination of a browser's windows** (choice D4 of the design). Nobody signed one that leaves no moment during which a window in view
  still shows the first person's sites, or an answer to their creation. The maintainer accepts that moment (ADR-ARCH-096
  decision 3, and the comment that §6 cites), so §6 rests on ADR-ARCH-090 and on what BP006-R8, BP006-R10, BP006-R11 and BP006-D3 require of the page, and builds
  nothing of the two positions on locks.
- **A protection against a very large number of creations**: no rate limit is part of this contract, and no `429`. A creation
  needs a signed-in person who holds the permission.
- **What a creator reads after #609.** This contract supposes that a creator reads the site they have just created.
  Otherwise a creation answered 201 would be answered 404 when sent again, and #609 would have to say what BP006-R8 becomes.
- **The size of a workspace.** Step 9 reads every site of the workspace that the person reads. Past 100 ms for this read, choice D3 of
  the design is opened again.

## 10. Verification

From the repository root, with Docker running, the commands of `apps/api/CLAUDE.md`:

```bash
dotnet build SaasBtp.slnx -c Release
scripts/ci/test-api.sh \
  --solution SaasBtp.slnx \
  -c Release \
  --no-build
```

One scenario, on the project that holds its test:

```bash
scripts/ci/test-api.sh \
  --project apps/api/src/modules/Site/tests/SaasBtp.Site.Adapters.IntegrationTests \
  -c Release \
  --no-build \
  --filter-method "*BP006_AC_13*"
```

The host proofs run on `apps/api/tests/SaasBtp.Api.IntegrationTests`, and the web application's with the commands of
`apps/web/CLAUDE.md`. Every identifier of §7 names at least one test once its part is delivered.
