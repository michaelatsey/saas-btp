# ADR-ARCH-090 — A company is founded on the web application: the names in the open page only, one outstanding reference per account, sending again by itself, and a token fresh for each founding

Status: accepted
Date: 2026-12-27
Refs: issue #553, parent #209; #558 and #559 (the page a signed-in person arrives on, in each application); BP-001
`process.md`, `acceptance.md`, `contract.md`; BP-002 `process.md` (BP002-D4); ADR-ARCH-038 decision 6;
ADR-ARCH-043; ADR-ARCH-051; ADR-ARCH-082; `naming.md`, "Aggregate identifiers".
The design by the two models, with its evidence and rejected options:
https://github.com/michaelatsey/saas-btp/issues/553#issuecomment-8128717232. The maintainer's decisions of
2026-12-27, in #553's Context, answer its question and simplify its choice D1 on the change of person.
Extends: ADR-ARCH-059 decision 13 (the client parts of BP-001); ADR-ARCH-018 decision 3 (two additive changes).
Amends: ADR-ARCH-064 decision 7 (two operations the generic forward refuses). The rest of each stands.
Supersedes: none.

## Context
BP-001 is delivered on the server only. Its client parts had no surface, and three of its rules asked for a request
kept on the device: found again after the application is closed and opened offline (BP001-AC-16), submitted when its
author signs in again (BP001-AC-18), unchanged after its first submission (BP001-AC-22). The web application is
online only (ADR-ARCH-059 decision 1).

- The API recognizes a repeated founding by its reference alone (`contract.md` section 3). A page that closes loses
  the reference while a submission can still found the company, and nothing bounds how late that is: reading that no
  company exists proves nothing. A new reference on return could therefore found a second company.
- No decision accepts that something typed by one person stays readable, in a shared browser, by the next.
- A founding needs a token issued at most 60 seconds before (ADR-ARCH-038 decision 6, held by ADR-ARCH-043). The
  web application's server holds the tokens, which last 10 minutes, and refreshes one only near its expiry.

A company is founded once, with one name to type. The simplest answer that never founds two is preferred to one that
never asks for that name again.

## Decision

### 1. The surface: the web application, alone
Its founding pages are usable in a phone's browser. The person gives the company's name; its other details are
completed later in their space, and are no part of this decision. The field application founds nothing and leads a
person without a company to the web application (#559).

| Scenario with a client part | Surface | Decided by |
|---|---|---|
| BP001-AC-02, the workspace's name offered | Web application | 1 |
| BP001-AC-07, 08, 23, a name missing or too long | Web application | 4 |
| BP001-AC-09, 10, the identity level | Web application | 4, 6 |
| BP001-AC-12, 24, giving up | Web application | 5 |
| BP001-AC-15, a lost answer | Web application | 2, 4 |
| BP001-AC-16, no connection | Web application, narrowed | 2, 3, 4 |
| BP001-AC-18, another person | Web application, narrowed | 2 |
| BP001-AC-22, a submitted description | Web application | 4 |
| BP001-AC-21, a reference that is not the person's | Web application, and the API | 2, 4 |
| BP001-AC-25, one founding at a time | Web application, and the API | 2 |
| BP001-AC-26, what a person is shown before founding | Web application | 1, 2 |

### 2. Where the request is kept: in the open page's memory
**The names.** They live in the memory of the open page, and nowhere else: not in the browser's storage, its form
restoration included, nor on the web application's server. There is no draft. They are erased when the page closes, at
sign-out, at success, at giving up, and when another account is found signed in. Going to another page of the web
application closes the founding page in this sense: Next.js can keep the state of a page that was left
(`cacheComponents`), so the founding page erases its names when it is left, not only when the document goes.

**The reference.** The platform keeps, in the Access module, the one unused reference of each account, without any
name (`access.founding_references`, `contract.md` sections 2, 3 and 5). A page asks for it before it shows a form. It
stays the same until a company exists under it, so a page opened again, a second page and a late submission all meet
on one reference, and at most one company comes of them. This is the maintainer's answer to the design's question:
one account has one founding outstanding at a time.
- An earlier attempt, a second open page or a late answer is never read as the wish to found a second company.
  Founding another one is an explicit choice, made once the person was shown the company that exists. The page's
  opening therefore says which companies the person was shown; every one that is not among them is shown first, even
  when the account's current reference is unused.
- The server gives the page a new reference after a 409, with the same names: the next one, recorded before that
  answer.

**The author.** With the reference, the server gives the page a digest of the account's identifier. Every call of
the page carries it. When it is not the session's, the server forwards nothing, and the page erases the names. This
digest is neither a token nor the session's identifier; it is the one thing about the account that a founding page
holds, and the sub-issue that builds it adds this exception to `apps/web/CLAUDE.md`.

**A change of person in the same browser.** The sign-in is unchanged, without a script.
- Every signed-in page, when it opens, says so to the other pages of the browser (Broadcast Channel). A sign-out is
  said the same way, and a founding page that hears it erases the names.
- A founding page hides the names as soon as it stops being visible, or when it hears that another page opened. It
  shows them again only after the server has said who is signed in: at once when it is visible, otherwise when it is
  visible again.
- The same account: shown. Another: erased. Nobody signed in, or no answer: hidden, and asked again. A sign-out that
  was not heard cannot be told from a session that ended: the names stay hidden until an account is confirmed.
- A newer message or change of visibility makes an earlier check void. Only a check started after the last of them
  shows the names, or applies an answer that arrived while they were hidden. An answer is never shown to an account
  other than the one that asked.
- A founding page that stays visible also asks by itself every 30 s, in every browser: it may have missed a message, or
  have no Broadcast Channel. Another account, or nobody signed in, has the effect above. When the server does not
  answer this check, the names are hidden in a browser without Broadcast Channel. With Broadcast Channel they stay
  visible: losing the connection does not blank the form while the page stays in view.
- A page that noticed neither a sign-out nor another person, in view or not, and whose next answered check finds its
  author signed in again, keeps the names and shows them to that author only.

Accepted by the maintainer: between a second person's sign-in and the reaction of a page still in view, the first
person's company name can stay on the screen for a moment, or until the next answered check when the page got no
message: with Broadcast Channel, a page that missed the message and whose checks get no answer keeps showing it until
one does. It was in view before that sign-in, and refusing a sign-in to hide it costs more.

| Moment | The open page (retained) | The browser's storage | The web server's session store | A draft in the API |
|---|---|---|---|---|
| Closing the page | The names are gone; a company the platform founded is found again | Kept | Kept if it had reached the server | As the session store |
| Losing the connection | Kept while the page is open | Kept | What was typed since is lost with the page | As the session store |
| Signing out | Erased; hidden when the page did not hear it | Kept, readable in the browser by the next person | Deleted with the session | Kept for the account |
| Another person signing in | Hidden, then erased | Readable by them with the browser's own tools | Not reachable | Not reachable |

This loss is accepted for this form alone. It is no precedent for what is captured on a site, which ADR-ARCH-051 and
ADR-ARCH-082 govern.

### 3. BP001-AC-16, narrowed
A request is kept through a lost connection while its page is open. Once the page was closed, only what the platform
had received is found again: the company, if it was founded. Otherwise the person types the name again. The web
application does not open offline. BP001-R6, BP001-D2, TSK-1, BP001-AC-16 and BP001-AC-18 are rewritten with this.

### 4. Sending again, by itself
One submission is in flight at a time, always with the same reference and names.

| Moment | What the page does | What the person sees |
|---|---|---|
| Before the first submission | Offline, nothing is sent; once the founding was asked, it is sent by itself when the connection returns | The names, editable; the founding will happen once connected; giving up is possible |
| After a submission without an answer | The names are locked. The same request goes again after 2, 4, 8 and 16 s, then every 30 s; nothing while the browser says that it is offline | « Création en cours », then « Réponse en attente », and that it goes again by itself |
| At reconnection, or when the page is visible again | The same request goes at once | « Création en cours », then the company |
| The page still open, out of view (another tab or application), then in view again without a connection | The request is kept, the names hidden until the server has confirmed the same person (point 2) | That the names come back with the connection |

- No answer is a network error, 35 s without one, or any 5xx.
- 20 s after the founding was asked, still without a result, « Réessayer » and « Abandonner » appear; sending goes on
  by itself. This replaces "after repeated failures".
- After its page was closed, a request is not sent again: no name was kept. The next opening shows the company, if one
  was founded, or the form.

| Answer | What follows |
|---|---|
| 201, 200 | The company. When its name is not the one typed, once trimmed as BP001-R7 says, an earlier request had succeeded: the person is told which company exists and which name was not founded, and may choose to found another |
| 422 on a name | The names are unlocked, the field is named, and missing is told from too long by the rule of BP001-R7 applied to what was typed |
| 409 | The next reference, the same names, sent again |
| 403 | The contact is to be confirmed; the names are kept; sent again when the person asks |
| 401 | The session ended: sending stops, and the names stay in memory, hidden. The page asks to sign in and warns that signing in from this page means typing the name again. The same person signed in from another page finds it as it was |
| 400, 413, 422 on a reference, any other 4xx | A defect: told, not sent again; giving up stays possible |

No refusal of a later submission proves that an earlier one, left without an answer, founded nothing.

These durations, and the 30 s of point 2, are first values, not measures. They are to be looked at again after trials
on the target networks.

### 5. Giving up
- **No submission is in flight, and none was ever left without an answer** (point 4, a 5xx included): the names are erased at once, offline too, and the person is back
  at the invitation with « Demande abandonnée. »
- **Otherwise**: no founding is sent any more. The page shows « Vérification en cours », lets a submission in flight
  end, 35 s at most, then the server reads whether the company exists, for this person
  (`GET /api/v1/organizations/{id}`). A read made before that end decides nothing.
  - It exists, or the submission in flight succeeded: the person enters the company.
  - 404: the names are erased, and the person is back at the invitation with « Demande abandonnée. Si l'entreprise a
    tout de même été créée, elle apparaîtra ici. »
  - No readable answer: the page says that it cannot tell yet, and repeats the read alone, at the rhythm of point 4.
    The person may resume the request or close the page.
  - 401: the person signs in again, and their first page shows the company if it exists.

A 404 is not proof. The reference stays the account's outstanding one: a late company belongs to the person, appears
the next time their companies are read, and a founding asked meanwhile uses the same reference. The old name or the new
one is founded, never both.

### 6. The token: refreshed for each founding
The web application's server has a route of its own for a founding. In order, it:
1. reads and checks the whole body, the session, then the author;
2. takes the session's lease (ADR-ARCH-064, Consequences), waiting 5 s at most;
3. always refreshes, whatever token the session holds, and never uses one that another request obtained;
4. writes the new tokens under the lease it still holds;
5. just before sending, measures on the process's monotonic clock the time since it sent the refresh call that was
   answered: past 30 s, nothing is sent;
6. calls the API, waiting 10 s at most, and only when the request arrived less than 21 s ago.

| What fails | Answer to the page |
|---|---|
| The refresh is refused | 401: the session is over |
| The lease is not obtained or is lost, the refresh does not answer, its tokens are not written, or 30 s or 21 s have passed | 503, nothing sent to the API: no answer, in the sense of point 4 |
| The API answers 401 | 503, and a log entry without the token; the next sending refreshes again |

There is no fallback to an older token. A token cannot be issued before it is asked for, so it is at most 30 s old
when it is sent, which leaves 30 s for its transit. The API's bound is unchanged and alone decides. The route ends
within 31 s (5 s, two refresh calls of 8 s, 10 s), below the page's 35 s; the 21 s of step 6 hold that sum when the
store's own waits add to it. Every other operation keeps today's rule.

## What it changes in other decisions
- **ADR-ARCH-059.** Decision 1 holds: online only. Decision 13 assigns the client parts of BP-002; the table of point 1
  assigns those of BP-001. That the web application "captures nothing offline" stays true: a founding asked offline
  waits in an open page's memory.
- **ADR-ARCH-064 decision 7.** The generic forward also refuses `POST organizations` and `POST founding-references`,
  compared as it compares the identity host's refused paths: a founding goes through its own routes only, with the author's
  check and point 6. The session store holds nothing of a request.
- **ADR-ARCH-018 decision 3.** One new operation, and one optional property of the founding, which is unchanged
  without it.
- **ADR-ARCH-051 decision 4.** Met: nothing is at rest in the browser.
- **BP002-D4.** Its last clause said that the rule for captures agrees with BP001-R6 for a kept founding request. A
  request is now erased where a capture is kept for its author, and point 2 accepts a moment of visibility. The clause
  becomes: a founding request follows its own rule, BP001-R6. The rule for captures is unchanged.
- **`naming.md`.** Unchanged: the web application's server is the client that makes the identifier before the first
  send, and the 409 is for an identifier that is compared with a resource.

## Consequences
- A person who closes the page before the platform received their request types one name again.
- A company given up can, rarely, appear afterwards. The person was told so.
- Access gains one table, its policies and one operation. The web application gains the founding's routes and its rule
  of refresh. `contract.md` says what each guarantees and how it is proved; the client sub-issues build them.
- A refresh whose answer is lost twice, or whose tokens cannot be written, may have used the refresh token. The next
  sending uses it again, and past 30 s the identity host ends the session (ADR-ARCH-044 decision 3): the person signs
  in again. This exists for every refresh; refreshing at each sending makes it slightly more frequent, and it is accepted.
- `access.founding_references` keeps, for each founding, an account's identifier and a reference, never a name.
- An identity host whose clock is more than about a minute behind the API's would have every founding refused. The log
  entry of point 6 shows it.
- To test on Chrome for Android, Safari on iOS and a desktop browser: the names gone after a reload, Back or a
  restored tab, and two windows side by side. The thumbnails that a system makes of open pages are out of reach.

What reopens it: an organization that can be deleted (its reference would look unused); a business rule that a company
given up must never appear (the API then needs an operation that blocks a reference); ordinary foundings that often take
more than 20 s; a rate limit on the founding; foundings refused for a token just refreshed.

## Alternatives considered
- **The field application, or both** (point 1). Rejected: a second form and a second set of rules for something done
  once per company. The maintainer directed the web application alone.
- **The request in the browser's storage** (point 2). Rejected: the next person can read it, and the maintainer
  directed that nothing stays beyond the open page.
- **The request, or its reference, in the web server's session store** (point 2). Rejected: the store has no backup,
  and signing out deletes the session. Losing the reference while a submission is in flight allows a second company.
- **A draft in the API** (point 2). Rejected: names, a changing state and an operation more, for one name typed once.
- **A new reference for each page, with a read on return** (point 2). Rejected: a 404 does not exclude a late company.
- **A reference row with a state, open or used** (point 2). Rejected: it needs the first `UPDATE` policy on an Access
  table, and whether the company exists already gives the state.
- **Holding a sign-in until every founding page has hidden its names** (Web Locks and a marker cookie, point 2).
  Rejected by the maintainer: it changes every step of the sign-in and can refuse one, for a name that was in view.
- **BP001-AC-16 whole** (point 3). Rejected: the web application would have to open offline.
- **Only a button to try again** (point 4). Rejected: the request must go again by itself.
- **A service worker's background sync** (point 4). Rejected: it stores the request beyond the open page.
- **Reading a 404 as proof after some delay** (point 5). Rejected: neither the network nor the transaction has a proven
  limit.
- **An operation of the API that makes giving up final** (point 5). Rejected: a table, a lock and an operation, for a
  case that the one reference already makes harmless.
- **Submitting again to learn the result** (point 5). Rejected: it could found the company after the person gave up.
- **Sending with the token held, and refreshing after a 401** (point 6). Rejected: tokens last 10 minutes and the bound
  is 60 s, so most foundings would be refused first.
- **Comparing the token's `iat` with the web server's clock** (point 6). Rejected: a clock 30 s ahead would refuse
  every founding. The time elapsed since the request's own refresh compares no clocks.
- **Accepting another request's new token** (point 6). Rejected: its issue time is not held.
- **A second sending inside the route after a 401** (point 6). Rejected: it doubles the route's time, and the page
  sends again.

## References
- The design's record and details:
  https://github.com/michaelatsey/saas-btp/issues/553#issuecomment-8128717232 and
  https://github.com/michaelatsey/saas-btp/issues/553#issuecomment-8128717503.
- `apps/web/src/server/bff/refresh.ts`, `forward.ts` and `token-endpoint.ts`, read on 2026-12-27.
- `apps/api/src/modules/Access/SaasBtp.Access.Features/Organizations/Found/FoundCompanyHandler.cs`, read on 2026-12-27.
