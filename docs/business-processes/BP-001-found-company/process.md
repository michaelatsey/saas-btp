---
id: BP-001
title: Found a company
status: validated
validated_by: michaelatsey
validated_on: 2026-12-31
issue: 162
applies: [INV-ACCESS-01, INV-ACCESS-02, INV-ACCESS-03, INV-ACCESS-04, INV-ACCESS-05, INV-ACCESS-06, INV-ACCESS-07, INV-ACCESS-08, INV-ACCESS-09, ADR-PROD-002, naming.md#aggregate-identifiers]
---

# BP-001 — Found a company

## Intent

A construction company director wants to start running their company's operations on the
platform. Founding gives them, at once, a company on the platform, its first workspace, and the
right to act in it, so that they can create sites and invite their team next.

## Actor and trigger

- **Actor**: the founder, a person signed in to the platform. Self-service: nobody on the platform
  side takes part.
- **Trigger**: the founder asks to found their company.

## Boundary

- **Starts** when a signed-in person asks to found a company.
- **Ends** when the company exists, Declared, with its first workspace, the founder is its owner
  and its first member, and the founder may act in that workspace; or when the founder abandons
  the request (TSK-3), or closes its page before the platform received it.

Out of this process:

| Out | Owner |
|---|---|
| Creating an account, signing in, the identity levels a process can require | BP-002 |
| Inviting someone, joining an organization, ending a membership or an access | BP-003, BP-004, BP-005 |
| Creating a site | BP-006 |
| Adding a workspace, transferring ownership, verifying the company | BP-007, BP-008, BP-009 |
| Giving, changing or withdrawing a role | BP-003, BP-004, BP-005, BP-010. The founder holds the Owner role through the ownership itself (`docs/domain/access.md`, What a person may do): this process creates nothing more for it |
| Delegation | Not yet a process |
| Subscription and billing | Not yet a process |

Founder access is the right to take part in the first workspace, not a set of rights: it is never
read as "may do everything".

## Precondition

The founder is signed in. The identity level founding requires (decision BP001-D1) is checked when
the company is founded (TSK-2), not before the founder describes it, so that a description is never
lost to a missing level.

## Flow

```mermaid
flowchart TD
  start([Founder asks to found their company]) --> describe["TSK-1 Describe the company:<br/>company name, first workspace name"]
  describe -->|A name is missing or too long| describe
  describe -->|Founder abandons| giveup["TSK-3 Give up the request"]
  describe --> online{Connected?}
  online -->|No| keep["Request kept in its open page<br/>for this founder"] --> online
  keep -->|Founder abandons| giveup
  online -->|Yes| found["TSK-2 Found the company"]
  found -->|Founded, now or earlier by this founder| done([Company Declared, first workspace,<br/>founder owner, member, and authorized in it])
  found -->|A name is missing or too long| describe
  found -->|Identity level not met| raise["Founder raises their level<br/>through BP-002, request kept"]
  raise --> online
  raise -->|Founder abandons| giveup
  found -->|Company reference already in use| renew["New company reference,<br/>description kept"] --> online
  found -->|No answer, or failure| retry["The same request is submitted<br/>again by itself when connected"] --> online
  retry -->|Founder abandons| giveup
  giveup -->|None under way, none without an answer| abandon([Abandoned, nothing created])
  giveup -->|The company exists| done
  giveup -->|The company is not found| late(["Abandoned. A company founded late<br/>appears among the founder's companies"])
  giveup -->|Cannot be known yet| giveup
  giveup -->|Founder resumes the request| online
```

## Tasks

### TSK-1 — Describe the company

| | |
|---|---|
| Trigger | The founder asks to found their company. |
| Performed by | The founder. |
| Preconditions | The founder is signed in. |
| Inputs | The company name, the only one to type; the name of its first workspace, which is the company name unless the founder changes it. |
| Rules | Both names are required; a name that is empty once its white space is removed (rule BP001-R7) counts as missing. Neither name may be longer than rule BP001-R7 allows; a longer name is too long. The first workspace takes the company name, shown with a way to change it. Names are taken as declared (INV-ACCESS-08), once the white space around them is removed (rule BP001-R7). When the description starts, the company to found has its **reference**: the one of the founder's outstanding founding (rule BP001-R8), which stays the same for every submission of this request (rule BP001-R3). From its first submission until the company is founded, the description cannot be changed, except when the answer is that a name is missing or too long; to found with other names, the founder abandons the request and starts a new one. The description is kept while its page stays open, through a lost connection included, until the company is founded or the founder abandons it. It is not kept once the page is closed: only what the platform had received is found again. A page that stays open but goes out of view, because the founder looks at something else, shows the names again only once the platform has confirmed that the same person is signed in, so not before the connection returns. The description belongs to the founder who started it (rule BP001-R6). |
| Outputs | A founding request: the two names and the company's reference. |
| Errors | A name is missing or too long (BP001-R7): the founder is told which, nothing is created, the description is kept. |
| Event | Founding requested. |

### TSK-2 — Found the company

| | |
|---|---|
| Trigger | The founder asks to found the company they described; the request is submitted once connected, and again by itself while it has no answer and its page is open. |
| Performed by | The platform. |
| Preconditions | The founder meets the identity level when the request is processed (BP001-D1). |
| Inputs | The founding request; the signed-in founder, never a person named in the request (rule BP001-R2). |
| Rules | In one indivisible step, the platform creates: the founder's profile if they have none (INV-ACCESS-01); the organization, Declared (INV-ACCESS-08), under the request's reference; its first workspace (INV-ACCESS-03, INV-ACCESS-04); the founder's ownership (INV-ACCESS-02); the founder's membership (INV-ACCESS-06); the founder's access to that workspace and to no other (INV-ACCESS-07, rule BP001-R4). Either all of it, profile included, exists afterwards, or none of it does. The three relations are created together but none is derived from another (INV-ACCESS-05). |
| Outputs | The founded company and its first workspace, which the founder can enter. |
| Errors | A name is missing or too long: back to TSK-1, nothing created. The identity level is not met: refused, nothing created, the request is kept while the founder raises their level through BP-002. The reference already identifies a company this founder owns: that company is returned and nothing new is created (rule BP001-R3); when it bears another name than the one described, the founder is told so (What the founder is told). The reference is the founder's own (rule BP001-R8) and already identifies any other company, including one the founder belongs to without owning it: refused, the founder learns only that the reference is in use (INV-ACCESS-09); the request receives a new reference and may be submitted again. The reference is not one the platform gave this founder, nor a company of theirs: refused as rule BP001-R8 says, nothing created, and not submitted again. No answer reaches the founder, or only that something failed: the submission is without an answer, the company may exist, and no later refusal proves that it does not. The same request is submitted again by itself when connected, and when the wait lasts the founder is offered to try again now or to abandon. |
| Event | Company founded. |

### TSK-3 — Give up the request

| | |
|---|---|
| Trigger | The founder abandons their request. |
| Performed by | The founder, then the platform when a submission is under way or was left without an answer. |
| Preconditions | The company is not known to be founded. |
| Inputs | The founding request. |
| Rules | When no submission of the request is under way and none was ever left without an answer (TSK-2), it is abandoned at once, connected or not. Otherwise it is not submitted any more, and the platform first finds out whether the company exists. If it does, the founder enters it. If it is not found, the request is abandoned, and the founder is told that the company will appear if it was founded all the same: a submission still on its way can found it later. While this cannot be known, the founder is told so, the platform keeps looking, and the founder may resume the request or close the page. Giving up never frees the reference (rule BP001-R8): a founding asked afterwards founds the old name or the new one, never both. |
| Outputs | The description is gone, and the founder is back where they are invited to found a company, or, when their companies could not be read, told so there and invited once they are; or the company, which the founder can enter. |
| Errors | The platform cannot be reached: nothing is concluded. |
| Event | Founding request abandoned. |

## States of a founding request

```mermaid
stateDiagram-v2
  direction TB
  state "Being described" as D
  state "Waiting for a connection" as W
  state "Submitted" as S
  state "Waiting for identity level" as L
  state "Giving up, being checked" as G
  state "Founded" as F
  state "Abandoned" as A
  [*] --> D: reference given to the company
  D --> W: no connection
  W --> S: connected
  D --> S: submitted
  S --> F: founded, now or earlier by this founder
  S --> D: a name missing or too long
  S --> L: identity level not met
  L --> W: level raised
  S --> W: reference in use, new reference given
  S --> W: no answer or failure, submitted again when connected
  D --> A: abandoned, no submission without an answer
  W --> A: abandoned, no submission without an answer
  L --> A: abandoned, no submission without an answer
  D --> G: abandoned, a submission without an answer
  W --> G: abandoned, a submission without an answer
  L --> G: abandoned, a submission without an answer
  S --> G: abandoned
  G --> F: the company exists
  G --> A: the company is not found
  G --> W: resumed
  F --> [*]
  A --> [*]
```

A request can end Founded only once, however many times it is submitted. In any state but Founded, closing
its page ends it as well: its description is gone. After that, or after Abandoned, the company can still come
to exist from a submission that had no answer. It is then the founder's, and a later description, which has
the same reference, finds that company instead of founding a second one.

## Rules of this process

- **BP001-R1** — Any signed-in person who meets the identity level may found a company, including a
  person who already owns or belongs to another one. Founding a second company is the same process.
- **BP001-R2** — The founder is always the signed-in person who submits the request.
- **BP001-R3** — One founding request produces at most one company, however many times it is
  submitted, including at the same time. The request is recognized by its company's reference.
  For this process, a repeated request is one whose reference identifies a company owned by the
  submitting person; any other use of the reference is refused. This applies the shared convention
  of `naming.md`, section "Aggregate identifiers".
- **BP001-R4** — The founder's access covers the first workspace only. Access to later workspaces is
  attributed by the processes that create them.
- **BP001-R5** — Two founders may declare the same company name. Each gets their own organization,
  and neither learns of the other (INV-ACCESS-09).
- **BP001-R6** — A request belongs to the person who described it. It is submitted only while that
  person is signed in. If someone else signs in on the same device, it is neither submitted nor
  shown to them, and it is gone: its author describes it again. Signing out erases it too. Two
  things are accepted: a name already on the screen when another person signs in can stay there
  until its page has noticed, which can wait for the connection, since losing it does not blank a
  page that stays in view; and a page that noticed neither a sign-out nor the other person, whether
  it was in view or not, keeps the names for their author, and once it has checked who is signed in,
  shows them to their author only. A capture made on a site is kept for its author instead (BP002-D4).
- **BP001-R7** — The company name and the first workspace name each hold at most 200 characters.
  Before a name is checked, counted or recorded, the white space before and after it is removed: the
  white space of the Unicode standard (spaces, tabs, line breaks). Zero-width characters, such as
  U+200B and U+FEFF, are not white space and count as characters. Nothing else in the name is
  changed. Characters are counted one per code the Unicode standard gives them, not by how they
  look on screen: a letter with its accent counts as one, the same letter written with a separate
  accent as two, and some emoji as several.
- **BP001-R8** — A person has one founding outstanding at a time, on all their pages and devices
  together. Until a company comes of it, every description they start is for that same founding and
  has its reference. An earlier attempt, a second open page or a late answer is never read as the
  wish to found a second company: founding another one is an explicit choice, made once the person
  was shown the company that exists. The platform gives the reference: a request sent from the
  founding page with one that it did not give this founder, and that is not a company of theirs, is
  refused, with the same answer whatever that reference identifies.

## What the founder is told

- A person with no company is invited to found one, and told that, if their company already uses
  Rocelis, they must not found it again but turn to the person in charge of it.
- A person who has one company arrives in it, without a choice to make. Founding another company is
  offered to them where their companies are listed.
- A person who has several companies is first offered to open each of them, and none is chosen for
  them. Founding another company comes second.
- When the person's companies could not be read, they are told so, never that they have none, and they
  are neither led into one nor invited to found one.
- While the request waits for a connection or an answer, the founder is told that it goes again by
  itself. They are not asked to check anything.
- Once founded: « Votre entreprise est créée sur Rocelis. » No text calls the company « déclarée »:
  in French, it reads as a filing with the administration. The founder reads it in the company they
  founded.
- When an earlier request succeeded after another name was typed, the founder is told which company
  exists and which name was not founded.
- After giving up, the founder is back at the invitation with a short message, without a page of its
  own. When their companies could not be read, the message is there all the same, and the invitation
  comes once they are read.

## Decisions of this process

- **BP001-D1 — Identity level for founding.** Founding requires the lowest identity level that BP-002
  defines: a confirmed contact. The levels themselves are defined by BP-002.
- **BP001-D2 — Founding requires a connection.** Nothing about a company can be used before it is
  founded, so founding is not done offline. A request described or asked without a connection waits
  in its open page and is submitted once connected (TSK-1, TSK-2, BP001-R6). It does not outlive that
  page: a company is founded once, with one name to type.

## Reading ADR-PROD-002

ADR-PROD-002 cites "task TSK-2 and rule RULE-3" of the July version of this process. They
correspond here to TSK-1 (describing the company) and to INV-ACCESS-08 (the organization is taken
as declared). Its decision is unchanged.

## Open questions

- What, beyond the two names, the company must declare before its first site (trade, country,
  registration number). Nothing else is required for founding today.
- Whether the number of companies one person may found is ever limited for product reasons, as
  opposed to abuse protection.
- Whether, and where, a founder is offered to join an existing company with a similar name. It
  would reveal that company to a non-member, which INV-ACCESS-09 forbids outside an invitation.
