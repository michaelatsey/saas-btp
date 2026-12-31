# ADR-ARCH-098 — The company is in the address: moving between companies and modules on the web, and what holds in the field

Status: accepted
Date: 2026-12-31
Refs: issue #656; its design record (ADR-ORG-017):
https://github.com/michaelatsey/saas-btp/issues/656#issuecomment-8263017216 (choices D1 to D6, checks V1 to V20) and
https://github.com/michaelatsey/saas-btp/issues/656#issuecomment-8263017641 (rejected options, evidence, assumptions); the two points
that the maintainer changed on 2026-12-31 after reading it, in the body of #656; BP-001 and BP-006.
Amends: ADR-ARCH-093 decision 1; ADR-ARCH-095 sections 5, 9 and 11. Extends: ADR-ARCH-059 decision 6; ADR-ARCH-064 decision 3;
ADR-ARCH-086 decision 4. Section 10 says which lines.

## Context
A person may work for several companies. No page of the web application says which one it concerns: with several, the company's place
says « Mes entreprises » and the pages list all of them. The addresses came in French with the menu, no customer has been given one, and
#619 is about to write them in English: it is the cheapest moment to decide what they hold.

- Two windows, a reload and a shared link rule out any answer kept outside the address.
- The tenant is the workspace, not the company (`docs/domain/access.md`), and a company may have several one day (BP-007).
- An address gives no right. The API decides (ADR-ARCH-070 decision 3), and a screen tests a permission, never a role
  (ADR-ARCH-095 section 5).
- The web application is online only (ADR-ARCH-059 decision 1).

Claude and Codex signed the six choices of the design. The maintainer then changed two points: the arrival of a person who has one
company (section 3), and when « Réglages » is offered (section 6).

## Decision

`C` stands for `/companies/{companyId}`, where `{companyId}` is the organization's UUID in canonical lower case.

### 1. The company is held in the path, and nowhere else
Every page that concerns one company is under `C`. A reload, a link and two windows side by side each keep their own company, and there is
no "current company" to store, to synchronize or to let expire.

| Left out | Why |
|---|---|
| A cookie, the session or the browser's storage | Two windows would contradict each other |
| A query parameter | Easily dropped from a link, and a layout does not receive it |
| The company's name, or a subdomain for each company | Names repeat and reveal; the session's cookie is bound to one host by its prefix (ADR-ARCH-064 decision 5) |
| The workspace in the path | A person works in a company (BP006-R5); BP-007 would split each company's pages; an owner may enter no workspace (INV-ACCESS-05) |
| A site's address without its company | The page would not say in which company it is, nor which menu it has, before a read |

### 2. What is above the companies, and how a company is named
- **For all their companies**: `/inbox`, `/tasks` and later `/today`. They are never filtered by a company: a danger in one must not wait until the
  person visits it. Each row names its company and opens under its `C`.
- **For the person alone**: `/account/**`.
- **The company's place** shows, under `C`, the label of that company, in the menus of the modules too. Outside `C`, it shows the only company of
  the person, or « Mes entreprises » when they have several.
- **The site header** also shows the label under `C` when the person has several companies, at every width: a phone hides the menu, and a folded one shows
  initials. When the company could not be read, the header says so and names none. The title of the browser's tab holds no company's name, since it stays in the
  history.
- **The label** is made by one function for every place that names a company:
  1. the company's name, or its workspace's name, without the word « espace », when the company cannot be read;
  2. when two labels of the person coincide, the workspace's name, then « Créée le ... » (BP006-R5);
  3. when they still coincide, or when a workspace's name or date is missing: « Réf. » and the last 8 characters of the company's identifier, or the whole
     identifier when those coincide too. The end is random, while a UUIDv7 begins with its time.

  Where room is short, the name is cut, never what tells two companies apart. The identifier comes from the person's own reads, never from the address
  alone.
- **The main menu outside `C`**: with one company, the entries of that company; with several, « Boîte de réception », « Mes tâches », then one link for
  each company. When the workspaces were not read, « Boîte de réception » and « Mes tâches » alone. The signed design did not say this last case; it
  follows from its rule that a failed read names no company.
- **A danger elsewhere**: the site header of every page that has a menu holds a link to `/inbox` with its count over all the companies, read again at each
  page and each return to the tab. A count that failed is said, never shown as zero. The first delivery that shows a danger on the web brings it. Which
  dangers alert whom is #364's.

Left out: an inbox and tasks for each company (a danger in another one would go unseen); the person's day on `/`, whose place is `/today`.

### 3. What opens Rocelis
`/` counts the distinct `organizationId` of the workspaces that the person may enter, joined with #164's list of their companies once it exists. All these
reads must have succeeded.

| The count | What `/` does |
|---|---|
| None | The invitation to found a company, where founding is open, and the advice for a company already on Rocelis (BP001-AC-26). `/inbox` and `/tasks` say the same; `/account/**` still opens |
| Exactly one | Leads to `C`, its first page, without a press. Founding another company is offered from `/account/companies` |
| Several | One link « Ouvrir [entreprise] » for each, none selected; then founding another, where founding is open |
| A read failed | Says so, with a retry. What was read stays. It never says that there is no company, leads nowhere by itself and offers no founding |

**The maintainer's change.** The design had the only company opened by a press, as BP001-AC-26 then asked. They want the person to arrive in it. No
address changes, and BP-001 is changed with this decision.

**Nothing of a former visit is remembered**, in the browser or on the server. The only company is not a remembered one. Reopening the last company was left
out: it opens a company that nobody asked for, two windows overwrite each other, and it can hide what waits elsewhere. It can be added later
without touching an address.

**After a founding**, the page opens the `C` of the company founded, where the confirmation shows. « Ouvrir X » opens the `C` of X. One exception: when the
answer gives a company that an earlier request founded under another name, the founding page stays, says which company exists and which name was not
founded, and offers to open that company or to found another (BP001-AC-25).

**After giving up a founding** (ADR-ARCH-090 point 5), a person whose companies were read and who has none goes to `/`. Everybody else goes to `/account/companies`: with one
company or several, it lists them and offers founding another; when they could not be read, it says so, with a retry, and offers founding once they are. The message of
that point shows on the page where they arrive, a failed read included. Sent to `/`, a person who has one company would be led into it and would meet neither the message nor
the offer. When the company was founded after all, the person enters its `C`.

**The return after signing in**, decided here and built in an issue of its own, created with the first notification that holds a link (#364):
- `POST /bff/sign-in` carries the path of the page, without its query, 200 characters at most;
- the server keeps it only when it matches the pages of section 5. Missing or refused, it is `/`, and the sign-in goes on;
- it goes from the login transaction's row to the tokens' row, then to the completed row, so that the last step asked again within 5 minutes leads to
  the same page. It is an added field: a row without it, written by the previous release, leads to `/`;
- it is taken out before the session is created, checked again before the redirect, built on the configured origin, and never logged;
- after a sign-out pressed in that page, no path is carried. After a failed sign-in, or a last step asked again once its cookie is cleared, the person
  arrives on `/`.

Left out: the path in the query of the sign-in's addresses, or in a cookie. The redirect URI is one exact address, and the browser would keep a trace of the
visit.

### 4. Changing company
The company's place opens a menu: each other company, as an ordinary link, then « Mes entreprises ». Nobody signs out, no choice is stored, and
another window does not move. « Créer une entreprise », which the maintainer approved for that menu (#653), keeps its place in it.

| From | To |
|---|---|
| A list or a page of a module | The same entry in the other company |
| An object or a form (`C/sites/{siteId}`, `C/sites/new`) | The list that holds it (`C/sites`) in the other company |
| `/`, `/inbox`, `/tasks`, `/account/**` | The other company's `C` |

- **Kept**: the entry, the appearance, the menu folded or not. **Dropped**: identifiers, the query (search, filters, page), and all that was typed.
- **An arrival that is refused** is said by the page at that address, naming the company entered: « Votre rôle dans [entreprise] ne permet pas d'ouvrir cette
  page », with a link to its `C`. When that company is no longer theirs, it is section 6's « not found ». Never a silent detour.
- **Typed and not sent**: erased, Back included, and never carried to the other company. The form says beforehand that leaving the page erases
  it. No dialog asks for a confirmation for one name; a longer form decides its own rule, for every way of leaving. The founding keeps
  ADR-ARCH-090.
- **A creation already sent** is not cancelled. It stays in the company it was sent for, and the page has already said that the site may appear in its list (BP006-R11).
- **Creating a site**: `C/sites/new` creates in `C` and names it. Nothing is asked while `C` has one workspace.

Left out: always going to the overview (people go on with the same work, and the refusal has its words); a « stay or leave » dialog; carrying the draft
(a site could be created in the wrong company); a choice of company in the form (the address names it already, and two answers could differ).

### 5. The addresses and the menus
Every segment is in English and in kebab-case; the words shown are not in it. « Constat » is the domain's own word, and stays. The language is in no
address: one link opens the same page for two people, each in their own language. A language segment was left out for that reason.

**The closed list.** A page that is not in it does not exist.

| Scope | Address | Today, in `apps/web/src/components/menu-entries.ts` |
|---|---|---|
| The person, all their companies | `/` | None: it is the arrival of section 3 |
| | `/inbox` | `/boite-de-reception` |
| | `/tasks` | `/mes-taches` |
| One company | `C` « Vue d'ensemble » | `/` |
| | `C/sites` « Chantiers » | `/chantiers` |
| | `C/sites/new`, `C/sites/{siteId}` | None: BP-006's |
| | `C/site-follow-up/journal` | `/journal-de-chantier` |
| | `C/documents` | `/documents` |
| | `C/dashboards` | `/tableaux-de-bord` |
| | `C/reports` | `/rapports` |
| One company, « Sécurité » | `C/safety/constats` | `/constats` |
| | `C/safety/audits` « Audits et inspections » | `/audits-et-inspections` |
| | `C/safety/briefings` « Causeries sécurité » | `/causeries-securite` |
| | `C/corrective-actions` | `/actions-correctives` |
| One company, « Réglages » | `C/settings/information` | `/informations`, and two lines of `/reglages` |
| | `C/settings/members` | `/membres` |
| | `C/settings/roles` | `/roles` |
| | `C/settings/subscription` | A line of `/reglages` |
| The person alone | `/account/profile` | `/mon-profil` |
| | `/account/security`, signing in and security | `/compte-et-securite`, its line on addresses and numbers |
| | `/account/devices` | `/compte-et-securite`, its line on devices |
| | `/account/preferences`, appearance and language | `/preferences`, its line on the language |
| | `/account/notifications` | `/preferences`, its line on what to be told |
| | `/account/companies` « Mes entreprises » | `/mes-entreprises` |
| Founding | `/companies/new`, behind the same setting as today | `/creer-mon-entreprise` (`apps/web/src/lib/founding-page.ts`) |

- An object is its list plus `/{id}`. Filters, search and page are in the query, within WEB-S4.
- The addresses of signing in, `/bff/**`, `/health/**`, `/.well-known/**` and `/field/sign-in/return` (ADR-ARCH-088) do not change.
- No former French address is redirected: it answers 404.

**Today's « Réglages » page** (`/reglages`) becomes a module, and its three lines keep a place (check V1):

| Its line | Where it goes |
|---|---|
| « Gérer l'abonnement et les factures. » | `C/settings/subscription` |
| « Tenir les listes de contrôle. » | `C/settings/information`, word for word, until `C/settings/checklists` exists and takes it |
| « Lire le journal d'activité. » | `C/settings/information`, word for word, until `C/settings/activity` exists and takes it |

#619 moves them. Until « Réglages » is offered (section 6), no menu leads to these pages: their lines are then read at their address only. This is a
consequence of the maintainer's rule, and it is said here so that neither line disappears without a word.

**Entrances without a page**, four temporary redirects (307): `/companies` to `/account/companies`; `/account` to `/account/profile`; `C/safety` to
`C/safety/constats`; `C/settings` to `C/settings/information`. The menu's entry of a module leads to its first page open to the person, not to the redirect.

**Which menu a page has is read from the address alone**, by its first segments. The person's own reads fill it, and a company that they do not hold gives
the main menu as on `/` (section 6):

| Address | Menu | Way back |
|---|---|---|
| `/account/**` | The person's | `/` |
| `C/settings/**` | « Réglages » | `C` |
| `C/safety/**` and `C/corrective-actions/**` | « Sécurité » | `C` |
| `/companies/new`, `/sign-in/**` | None | |
| Anything else | The main menu | |

A press on « Sécurité » or « Réglages » replaces the content of the one menu by the module's pages. Roles and permissions leave the main menu. Giving another part a menu of
its own changes this table, never an address. `C/corrective-actions` is not under `C/safety`: corrective actions are a context of their own, fed by safety and by
quality (`architecture.md` section 1), and the address would be wrong the day quality arrives.

**Reserved, and not built**: `/today`, `C/quality`, `C/resources`, the rest of `C/site-follow-up`, `C/settings/checklists`, `C/settings/activity`,
`C/settings/workspaces`.

### 6. What is not the person's, and « Réglages »
The read of the page decides, at each call, and the API has the last word. No page, layout or proxy decides a right.

| Case | Answer |
|---|---|
| A company that is not theirs, does not exist or is malformed | « Cette page n'existe pas, ou vous n'y avez pas accès », a link to `/`, and the main menu as on `/`, whatever the menu that the table of section 5 gives the address: no link is made under an identifier that is not theirs |
| A site that they do not read, or that does not exist | The same text and the same status |
| A site under another company, even when they read both | The same, once the workspaces were read. The right company is not named, and nothing redirects. The server compares the site's workspace with those of `C` before it sends anything |
| An address outside the list | The router's 404, whatever the identifier |
| A page whose permission they lack, in a company they see | Their role does not allow it |
| Permissions absent, unknown or not read | Nothing is offered, and the page says that it could not be read, never that the role refuses |
| Nobody signed in | The invitation to sign in, the same for every address |

- **A company is theirs** when its identifier is among their workspaces or, under `C/settings`, when `GET /api/v1/organizations/{id}` answers 200. An owner may enter no
  workspace (INV-ACCESS-05). Once #164's list of the person's companies exists, a company of that list is theirs too, at every address under `C`: `/` never leads to a
  page that says it does not exist. #164 says what `C` shows to somebody who enters none of its workspaces.
- **The status** is the same for every hidden cause. Decided once the answer has begun, a refusal keeps 200 with `noindex` (Next.js, `not-found.md`).
- **When the workspaces could not be read**: a site that was read is shown, saying that its company could not be verified; `C/sites` shows every site that was
  read, by workspace, saying that it cannot tell which belong to this company; creating is not offered. When a company's name alone
  failed, its pages stand under the name of its workspace.

Left out: redirecting a site to its real company (the window would change company without a press); a 403 for a hidden company (it reveals that it
exists); hiding a site because another read failed; a check in the layout or the proxy.

**« Réglages »** is offered to whoever may open at least one of its pages, and to nobody else. **The maintainer's change**: it does not wait for #164 as a whole.
- The first issue that builds one of its pages names the permission of that page, held on the company, and brings the API's answer that says who holds
  it. The module is offered from then on, and to nobody before, the founder included.
- The owner holds it through the ownership, by the Owner role (INV-ACCESS-12). A screen still tests the permission, never a role nor an ownership.
- Members: `invite_person`, `withdraw_person` or `give_role`. Roles: `give_role`. Information and subscription: the tokens that the issues which build them name.
- Until a page is built, its address holds no data and says « En préparation » to whoever sees the company.

### 7. Several workspaces in one company
`C` shows all that the person reads in the company. `?workspace={id}` narrows a list, and a site's identifier already determines its workspace. BP-007 adds that
query, `C/settings/workspaces` and the choice of a workspace in `C/sites/new`. It changes no address. Nothing of it is built now.

### 8. Next.js
Read in the guides bundled with 16.5.3 (`apps/web/node_modules/next/dist/docs/app/`), or tried during the design, as marked.

- **Static, the same for everybody**: the document, the styles, the frame, the waiting state and, for each route, its title, its sentence and its placeholder, from the
  menu's list. No `generateStaticParams` for the company. What depends on it awaits `params` under `<Suspense>`.
- **The first step, in #619**: a `<Suspense>` with the pending account as its fallback, above `FreshNames` in `apps/web/src/app/(product)/layout.tsx`. Without it the build fails on a
  dynamic segment (tried).
- **One layout for the four menus.** It awaits nothing above its children and decides nothing: a layout does not render again on navigation (`layout.md`). A client function
  reads the menu from the path.
- **Read again at each change of path**, so of company: the session, the workspaces, the companies' names, the permissions and the page's data. For each workspace, the data
  layer gives its identifier, its `organizationId`, its name, its company's name, its permissions and its `createdAt`, joined by identifier. #619 needs the first two. The server
  filters by company before it answers, except in the failed read of section 6.
- **Never kept from one company to the next, in the browser**: names, rows, permissions, counts, drafts, references, confirmations, late answers. Nothing goes to its storage. Next.js
  keeps up to 3 routes hidden in the document with their state (`preserving-ui-state.md`), so a page that is hidden clears its draft and stops its timers, listeners and requests.
- **A form takes its company and its workspace from the read that opened it**, never from `useParams()`, which gives the new company to the hidden page (tried).
- **Never kept on the server**: only React's `cache`, within one request. No `use cache`, its private variant included.
- **Common to all the companies**, and not kept data: the session's cookie, `sidebar_state`, the appearance.
- **Links** keep the default prefetch, which loads the route's App Shell, shared whatever its parameters (`adopting-partial-prefetching.md`). Never `prefetch={true}` to another company.
- **The arrival of section 3**: a redirect decided once the answer has begun is made by the page in the browser (`redirect.md`), so `/` shows its waiting state until then.
- The checks of the session of ADR-ARCH-096 decision 3 do not change: changing company is not changing person.

Left out: a root layout for each menu, or a full load at each change (the instant change of page would be lost); a provider above the pages that holds the
company (a layout stays mounted, so nothing would prove that its data belongs to the new address); a cache by company (WEB-P5 asks for a decision of its own); a React
key on the company (it would not clear the hidden page).

### 9. The field application
**These rules hold**: a site is shown with its company when the person has several; a page across companies names the company on each row; a link or a parameter gives no
right; a screen tests a permission, never a role; nothing typed for one company moves to another; the same technical words (`sites`, `constats`, `corrective-actions`).

**These do not**: the web's addresses, `/companies/{companyId}` and the change of company. There is no current company there. The person chooses a site, from one list of all
their sites grouped by company, and the site gives its workspace and its company. Routes are by object, such as `/sites/{siteId}`. The App Link stays
`/field/sign-in/return` alone (ADR-ARCH-088), and the web's links open in the browser. Founding, administering and creating a site stay on the web.

- **A capture waiting to be sent keeps its company and its site.** Its author, its workspace and its target are written in the journal before the screen confirms it (ADR-ARCH-082),
  and nothing shown later changes them. The sender sends the person's waiting operations of every company, whatever is on the screen, and the count of what waits or was refused covers
  them all. Opening another site sends, clears and reassigns nothing.
- **Offline**, a route opens only what the device holds for the signed-in person. Otherwise it says that this is not on the device, never that it does not exist nor that
  an access was withdrawn. A link to no route follows ADR-ARCH-069. An access that ends follows ADR-ARCH-083 section 3.
- **The company's name** does not reach a device today. #364's contract names that column, for a person who may read the company only (INV-ACCESS-09). Without it, the
  workspace's name is shown, without « espace » for a person who has one.
- **Left to #364**, as business rules: what becomes of a form begun and not recorded when another site is opened, for which the web's erasing is no precedent (ADR-ARCH-090 point
  2), and whether the application reopens on the last site.

Left out: choosing a company first and keeping it on the device (one more step before each capture, and an invitation to capture in the wrong place); synchronizing or sending the company
shown only (ADR-ARCH-083 refuses a parameter that the client chooses); opening the web's addresses.

### 10. What this replaces in accepted decisions

| Clause | What it said | What holds now |
|---|---|---|
| ADR-ARCH-093 decision 1 | « Sécurité » unfolds in the menu, as in `sidebar-07` | It is a module: a press replaces the content of the menu (section 5). The rest of the decision stands, the company's place included |
| ADR-ARCH-059 decision 6 | The login transaction holds `state` and the PKCE verifier | It may also hold a path (section 3), from the issue that builds the return |
| ADR-ARCH-064 decision 3, ADR-ARCH-086 decision 4 | A row holds a session's tokens; the completed row, the new session's identifier for 5 minutes | The two rows of a sign-in under way may also hold that path. A session never does |
| ADR-ARCH-095 section 5, Screens | « With #164, the organization's representation gains the company's » permissions | It gains them with the first issue that builds a page of « Réglages », for the permission of that page. #164 brings the others |
| ADR-ARCH-095 section 9, item 4 | #164 and #165 bring `access.may_in_organization` | The first issue that builds a page of « Réglages » brings the function, whichever issue it is, with what the permission of its page needs: the Owner role through the ownership, since no role is given yet. #164 extends it to the roles given to people, and #165 uses it. When #164 comes first, it brings the function whole, as section 9 said |
| ADR-ARCH-095 section 11, V1 | #164 proves the level of the three company tokens | That issue proves the level of the token it names, refused when asked of a workspace, whether it is a new token or one of the three. #164 keeps those that no page brought before it |
| ADR-ARCH-095 section 11, V8 | #164 proves the company's tokens through the catalogue | That issue proves it for its token, absent from Owner's rows and refused to the current owner included. #164 keeps the others |
| ADR-ARCH-095 section 11, V11 | #164 compares the company's list with `access.may_in_organization` | That issue proves, for its token, that the API's answer equals `access.may_in_organization` on the same data, and that the page and the menu open only when the answer holds it. #164 keeps the others |

ADR-ARCH-090 stands. Where it says that a person's first page shows their company, that page is now reached through `/`; where it says that the person is back at the
invitation, section 3 says at which address.

### 11. What must change to follow it
The bodies of the issues are changed once this is merged. Each issue that builds changes its own lines of the documents.

| Issue | What changes in it |
|---|---|
| #619 | Takes the list, the redirects and the menu table of section 5, the lines of today's « Réglages », the `<Suspense>` of section 8, and the workspace's and the company's identifiers from the data layer |
| #604 | `/` and its four arrivals; « no identifier of a company is in the address » becomes « no name of a company, and neither the name nor the identifier of a person »; founding another company offered from `/account/companies` too |
| #653 | The label, the site header, the menu that changes company, the main menu outside `C`, the modules' menus, « Réglages » hidden until one of its pages is built |
| #603 | Where a person who gives up a founding arrives (section 3), with its browser proof: none, one, several, and a failed read, where the message shows and founding is offered only after a retry that succeeds. Also what is shown when the person gives up without a connection, which this decision leaves to it (BP001-AC-12) |
| #642 | `C/sites` and `C/sites/{siteId}`: the sites of one company, the wrong company, the unread workspaces |
| #643 | `C/sites/new`: offered in `C`, to a person who has several companies too; clears its form when hidden, and says so beforehand; after a 404, a link to `/account/companies` and no new sending |
| #644, and its feature #632 | Lose the choice of a company; keep the proofs with two companies (the right one named, the same names, another window that changes nothing). The choice of a workspace goes to #168 |
| #620 | The words of section 6 |
| #657, #624, #664 | The new routes; the default prefetch of section 8 |
| The first issue that builds a page of « Réglages » | The permission of that page and the API's answer (sections 6 and 10) |
| #164, #661 | The other tokens; #164 also the list of a person's companies, before anybody can belong to one without entering a workspace, and what `C` then shows them (section 6) |
| #168 | Section 7 |
| #364 | Cites sections 2, 3 and 9: the danger's place, the company's name on a device, and the test that captures in one company, opens a site of another offline, restarts and reconnects |
| A new issue, created with the first notification that holds a link | The return after signing in |

| Document | What changes, and with which issue |
|---|---|
| `docs/business-processes/BP-001-found-company/`, `docs/business-processes/BP-006-create-site/` | Changed with this decision |
| `.claude-context/context/architecture/conventions/web.md` | WEB-S4, with this decision. WEB-A2: its line of what is missing is removed by #619. WEB-P5 and WEB-R4: #643 adds to both the browser test with two companies, which types in the form of the first, changes to the second, goes Back, and finds neither the draft nor a name of the other company |
| `apps/web/CLAUDE.md` | #619: the addresses, the founding page's included, the boundary, the identifiers that the data layer returns. #653: « Sécurité » and « Organisation ». #643: `useParams()`. The return's issue: the rows of the sign-in |
| `design/README.md` | #653: the company's place, the site header, « Sécurité » that no longer unfolds, « Organisation » that leaves the menu |

### 12. The checks of the design
Each issue takes its own on a line `Implements design: ...` (ADR-ORG-017). Their criteria are in the design record.

| Check | Issue |
|---|---|
| V1 | This decision (section 5) |
| V2, V3, V16 | #619 |
| V4 | #604 |
| V5, V10, V17 | #653 |
| V9, V11 | #643, #644 |
| V13, V18 | #642 |
| V14 | #620, #642 |
| V12, V15 | The first issue that builds a page of « Réglages », then #164 |
| V6, V7 | The issue on the return after signing in |
| V8, V19, V20 | #364 |

Two criteria are read with the maintainer's changes. V4: with one company, the person arrives in it, and founding another is offered from
`/account/companies`. V15: « before #164 » means before the first page of « Réglages » is built.

## Consequences
- An address holds identifiers that people see. They reveal nothing: a company that is not theirs is answered as one that does not exist.
- A kept link opens the same page in the same company, for whoever may see it.
- Changing company costs a read of the person's workspaces, as any change of page does today.
- Until a page of « Réglages » is built, the company's information, members and roles are in no menu. They say « En préparation » today.
- With one company, `/` is only passed through. Founding another is one step further, under « Mes entreprises ».

**What reopens it**: the workspaces of one company that must be entered apart, each with its own menu (`C/workspaces/{id}` is then added); a site that may move to another
company; a test that shows a name, a row or a draft of one company in another (a full page load is then taken); reading all the workspaces and sites in more than 500 ms at the
75th percentile (the API then needs a filter by company); the API that gives a site's company with the site; an alert that must reach a person outside the
application; captures past 60 seconds because of one list of sites, or a capture that belongs to a company without a site.

## References
- Next.js 16.5.3, bundled guides: `api-reference/config/next-config-js/redirects.md`, `api-reference/functions/not-found.md`, `api-reference/functions/redirect.md`,
  `api-reference/file-conventions/layout.md`, `guides/preserving-ui-state.md`, `guides/adopting-partial-prefetching.md`.
- `docs/domain/access.md`, `docs/domain/site.md`; `docs/business-processes/BP-001-found-company/`, `docs/business-processes/BP-006-create-site/`.
