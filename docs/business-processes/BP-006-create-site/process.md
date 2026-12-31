---
id: BP-006
title: Create a site
status: validated
validated_by: michaelatsey
validated_on: 2026-12-31
issue: 167
applies: [INV-SITE-01, INV-SITE-02, INV-SITE-03, INV-ACCESS-05, INV-ACCESS-09, INV-ACCESS-11, INV-ACCESS-12, INV-ACCESS-14, INV-ACCESS-18, BP-001, BP-002, ADR-ARCH-031, ADR-ARCH-095, naming.md#aggregate-identifiers]
---

# BP-006 — Create a site

## Intent

A company has work to follow on a construction site. Giving the name of the site is enough: the site
then exists on the platform, and safety work can be recorded against it. The person finds it again
among their sites, and opens it.

## Actor and trigger

- **Actor**: a person who may create a site in a workspace (rule BP006-R1). In this first version it
  is the founder, who is alone in their company.
- **Trigger**: the person asks to create a site, because work is to be followed there.

## Boundary

- **Starts** when a person asks to create a site.
- **Ends** when the site exists in the workspace, under its name, « En cours », with who created it
  and when, and the person finds it in their list and opens it; or when the person leaves the
  creation (TSK-3), or opens a site that already has this name instead.

Out of this process:

| Out | Owner |
|---|---|
| Founding the company and its first workspace | BP-001 |
| Signing in, and the end of a session | BP-002 |
| Adding a workspace | BP-007 |
| Inviting someone, giving a role | BP-003, BP-004, BP-010 |
| Which sites a person other than the founder reads | #609, settled before anyone else can join a company |
| Saying what is built on a site, correcting its name | #614 |
| Changing the state of a site, setting one aside | #615 |
| Recording safety work against a site | #364 |
| Creating a site from the field application | Not offered (decision BP006-D2) |
| The limit of a subscription | Not yet a process (rule BP006-R14) |

## Precondition

The person is signed in and takes part in a workspace. Whether they may create a site there is
checked when the site is created (TSK-2), whatever the page offered before.

## Flow

```mermaid
flowchart TD
  start([Person asks to create a site]) --> name["TSK-1 Name the site"]
  name -->|Leaves| none([Left, nothing created])
  name -->|Person presses « Créer »| online{Connected?}
  online -->|No| offline["Told that a connection is needed<br/>and that nothing was created"] --> name
  online -->|Yes| create["TSK-2 Create the site"]
  create -->|Created, now or by an earlier sending| done(["Site « En cours », in the list,<br/>opened from there (TSK-4)"])
  create -->|Name missing or too long| name
  create -->|A site that the person reads has this name| warn{Person decides}
  warn -->|Opens the existing site| existing([No new site])
  warn -->|Confirms another one| create
  warn -->|Changes the name| name
  warn -->|Leaves| leave
  create -->|Not allowed, or no such place| refused([Refused, nothing created by this sending])
  create -->|Reference used by a site<br/>that is not of this creation| renew["New reference, name kept"] --> name
  create -->|No answer| unknown["Told that the result is not known"]
  unknown -->|Person sends again| create
  unknown -->|Leaves| leave["TSK-3 Leave the creation"]
  leave --> late(["Left. A site created all the same<br/>appears in the list"])
```

## Tasks

### TSK-1 — Name the site

| | |
|---|---|
| Trigger | The person asks to create a site. |
| Performed by | The person. |
| Preconditions | The person is signed in, and creating is offered to them (rule BP006-R3). |
| Inputs | The name of the site, the only thing to type; the company that the person is in, which says where the site goes (rule BP006-R5). |
| Rules | The name follows rule BP006-R4. The page shows in which company the site will be created (rule BP006-R5). The creation has its **reference** from the start: it is the same each time this creation is sent (rule BP006-R8). The name typed is kept while the page stays open, through a lost connection included, and no longer (rule BP006-R10). |
| Outputs | A site creation: the name, the place and the reference. |
| Errors | The name is missing or too long: the person is told which, nothing is created, what they typed is still there. |
| Event | Site creation requested. |

### TSK-2 — Create the site

| | |
|---|---|
| Trigger | The person presses « Créer », confirms that they want another site of the same name, or sends again a creation that got no answer. |
| Performed by | The platform. |
| Preconditions | The person is connected (decision BP006-D2). They may create a site in this workspace at the moment the site is created (rule BP006-R1). |
| Inputs | The site creation; whether the person confirmed another site of the same name; the signed-in person, never a person named in the creation (INV-SITE-03). |
| Rules | The platform creates the site in the workspace shown to the person (INV-SITE-01), under its name, « En cours » (INV-SITE-02), with its creator and its date (INV-SITE-03). Either all of it exists afterwards, or nothing does. When the person reads a site of this name in this workspace, they are warned first (rule BP006-R6). |
| Outputs | The site, in the list and on its own page. |
| Errors | No connection: the person is told that creating a site needs one; nothing leaves the page, and the person presses again once connected (decision BP006-D3). The name is missing or too long: back to TSK-1. A site of this name exists: rule BP006-R6. The person may not create a site there: rule BP006-R2. The session has ended: refused, and the person is asked to sign in again, never told that they lack a right. The reference already identifies a site: rules BP006-R8 and BP006-R9. No answer, or only that something failed: the person is told that the result is not known, and may send again or leave (rule BP006-R11). |
| Event | Site created. |

### TSK-3 — Leave the creation

| | |
|---|---|
| Trigger | The person leaves the page of the creation, at any time. |
| Performed by | The person. |
| Preconditions | None. |
| Inputs | The site creation. |
| Rules | When nothing was sent, nothing is created. When a sending is under way or got no answer, leaving cancels nothing: the person is told that the site may still appear in the list (rule BP006-R11). |
| Outputs | The name typed is gone. A site already created stays. |
| Errors | None. |
| Event | None. |

### TSK-4 — Find a site and open it

| | |
|---|---|
| Trigger | The person opens « Chantiers » in one of their companies, or a site from there. |
| Performed by | The person, then the platform. |
| Preconditions | The person is signed in. |
| Inputs | The company that the person is in; for one site, the site chosen. |
| Rules | The list and the page of a site show what rules BP006-R12 and BP006-R13 say. |
| Outputs | The sites of this company that the person reads, or that there is none yet; the offer to create one, under rule BP006-R3 only, an empty list included; the page of the site chosen. |
| Errors | The sites, or the site, could not be read: the person is told so and may try again. They are never told that there is no site, nor that a creation failed. The person does not read this site, or it does not exist, or it is opened in a company that is not its own: the same answer in every case, which does not name the right company. When the platform could not read which company the site belongs to, a site that the person reads is shown, and they are told that its company could not be verified. |
| Event | None. |

## States of a site creation

```mermaid
stateDiagram-v2
  direction TB
  state "Being named" as N
  state "Sent" as S
  state "Name already taken, to confirm" as W
  state "Result not known" as U
  state "Created" as C
  state "Refused" as R
  state "Left" as L
  [*] --> N: reference given to the creation
  N --> S: person presses « Créer », connected
  S --> C: created, now or by an earlier sending
  S --> N: name missing or too long
  S --> N: reference used by another site, new one given
  S --> W: a site that the person reads has this name
  S --> R: not allowed, or no such place
  S --> U: no answer
  W --> S: confirmed
  W --> N: name changed
  U --> S: sent again by the person
  N --> L: left
  W --> L: left, or existing site opened
  S --> L: left
  U --> L: left
  C --> [*]
  R --> [*]
  L --> [*]
```

A creation gives at most one site, however many times it is sent. After Left, or after a refusal
that follows a sending without an answer, the site can still come to exist from that earlier
sending: the list shows it. The end of the person's session, or somebody else signing in, ends the
creation from any state, as leaving does (rule BP006-R10). These are the states of the creation.
Those of the site are in `docs/domain/site.md`.

## Rules of this process

### Who creates

- **BP006-R1** — A person creates a site in a workspace when INV-ACCESS-14 lets them do the act
  « create a site », which ADR-ARCH-095, section 2, gives to roles. The founder holds it through the
  ownership (INV-ACCESS-12), whenever their company was founded, with nothing to set first. Neither
  owning the company without an access to the workspace, nor a function, nor a right held elsewhere,
  nor having created another site is enough. The right is the one that holds at the moment the site
  is created: a page still open, or an earlier sending, keeps none alive. A right withdrawn later
  leaves the site as it is.
- **BP006-R2** — A person who takes part in the workspace but may not create a site is told that
  their role does not allow it, and never that a subscription is the reason. To a person who does
  not take part in it, the answer is the one given for a workspace that does not exist. When it
  cannot be established what the person may do, nothing is created, and they are not told that their
  role does not allow it.
- **BP006-R3** — Creating a site is offered only where the platform knows, from what it has just
  read, that the person may do it. When this is not known, creating is not offered, an empty list
  included, and the sites that could be read are still shown.

### The name and the place

- **BP006-R4** — The name alone is enough to create a site. It follows the rule of a company's name
  (BP001-R7), its limit and what is removed around it included. A name that is too long is refused,
  never shortened. Nothing else is asked, and nothing is invented for the site or presented as
  missing from it.
- **BP006-R5** — The creation always shows in which company the site will be created, and the site
  is created there and nowhere else. It is the company that the person is in when they ask to create
  a site: they are asked nothing, however many companies they have, and what another page shows
  changes nothing of it. To create a site in another company, they go to that company first. The
  company is enough to say where a site goes, or where it is, as long as a company has one
  workspace: BP-007, which adds others, says how they are told apart. When two companies of a person
  have the same name, the name of their workspace is shown beside it wherever the two must be told
  apart; when these are the same too, the date of creation is added, « Créée le 30/12/2026 à 14:05 »,
  in the browser's time zone, without the word « espace »; when they still cannot be told apart, or
  when that name or that date is missing, « Réf. » and the end of the company's own reference, or the
  whole of it if the ends are the same too.
- **BP006-R6** — Two sites of a workspace may have the same name. When the person reads a site of
  the workspace that already has the name they give, they are warned before anything is created:
  they open that site, confirm that they want another one, change the name, or leave. Without a
  confirmation nothing is created; once given, it holds for this creation, under the name confirmed,
  each time it is sent. A confirmed site is a separate one, and the first is unchanged. The warning
  speaks only of sites that the person reads in this workspace: of any other, nothing is said and
  the site is created. Two sites created at the same moment under the same name both exist, and
  neither person may have been warned.
- **BP006-R7** — Two names are the same when only capitals, accents or spaces differ: « Residence du
  parc » and « Résidence du Parc » are.

### Sending, and sending again

- **BP006-R8** — One creation gives at most one site, however many times it is sent, including at
  the same time. It is recognized by its reference, as `naming.md`, section "Aggregate identifiers",
  says, and by the person who sends it: it is the same creation only when the same person sends the
  same reference. When that creation already gave a site, and the person reads it, that site is given
  back as it is: the name, the place or anything else sent this time changes nothing of it, no other
  site is created, and the person is not warned about the very site that this creation gave. When the
  site has another name than the one sent, the person can see it: they are never told that a site of
  the new name was created. What is answered when the person reads the site but may no longer create
  one is left to the contract, as said below. Any other use of a reference that identifies a site
  gives nothing back: rule BP006-R9 applies. A new creation, asked on purpose, has its own reference
  and gives its own site.
- **BP006-R9** — When the reference identifies a site that does not come of this creation, the
  creation is refused in a workspace where the person takes part, whether they read that site or
  not. They learn only that the reference is in use, the creation receives a new one, and the person
  can send it again. A site that does come of this creation, and that the person no longer reads, is
  not such a case: the creation, sent again, gives no other site, is given no new reference, changes
  nothing of the site and reveals nothing of it. The answer does not confirm that the site exists,
  and does not lead the person to send it as a new creation. Having created a site gives no lasting
  access to it: a person who no longer takes part in its workspace gets the answer of rule BP006-R2,
  whether they send the creation again or open the site.
- **BP006-R10** — A creation belongs to the person who began it. It is never sent under another
  person. The name typed is gone when they leave the page, when their session ends or when somebody
  else signs in on the same browser. Neither that name nor the answer to the creation is given
  to the next person. The list of the next person follows rule BP006-R12: once the platform could
  read which company the sites belong to, it holds every site of the company they are in that they read
  themselves, one that both people read included, and no other.
- **BP006-R11** — « Nothing was created » is said only when it is certain. Once a sending got no
  answer, the person is told that the result is not known, and no later loss of connection nor
  refusal is presented as proof that no site exists. While a sending is under way or has no answer,
  its name cannot be changed on the page: to use another name, the person leaves and
  starts a new creation, which is a separate one. They may leave at any time. They are told that the
  site may still appear in the list, and nothing calls the creation cancelled.

### What is shown

- **BP006-R12** — « Chantiers » is a page of one company, the one that the person is in. It holds
  every site of this company that the person reads (INV-ACCESS-18), whatever its state, and no site of
  another. Each site is shown with its name and the day and time of its creation, which tells apart
  two sites of the same name. When the platform could not read which company the sites belong to, the
  page still shows every site that the person reads, those of each workspace together, and says that
  it cannot tell which ones are of this company; the page of a site that they read is then shown in the
  same way, saying that its company could not be verified.
- **BP006-R13** — The page of a site shows its name, its state and the date of its creation, with
  « par vous » for the person who created it. To anybody else it shows the date alone: no phone number
  nor e-mail address of the creator is shown.
- **BP006-R14** — Every site is created by this process, one way in for all, where the limit of a
  subscription can be checked later, after the right of the person. No such limit exists: no number
  of sites is refused for that reason.
- **BP006-R15** — This process neither renames nor removes a site. One created by mistake stays in
  the list.
- **BP006-R16** — A person who has one workspace never reads « espace » or « espace de travail ».

## Decisions of this process

- **BP006-D1 — No proof beyond being signed in.** Creating a site asks for the lowest identity level
  (INV-ACCESS-11), as founding does (BP001-D1). Every signed-in person meets it (BP002-R4): no
  second check appears. Creating a site costs nothing, gives nobody a right and erases nothing.
- **BP006-D2 — On the web application, with a connection.** A site is created neither from the field
  application nor without a network.
- **BP006-D3 — The person sends again, never the page.** A creation that did not leave the page, or
  that got no answer, goes again only when the person presses the button. There is one name to type,
  by a person who is online.
- **BP006-D4 — The company declares nothing more before its first site.** This answers the first
  open question of BP-001. A process that needs a fact about the company asks for it.
- **BP006-D5 — The list and the creation follow the company that the person is in.** A person who has
  several companies goes from one to another without signing out, and each has its own « Chantiers ».

## Left to the contract

- Whether a creation that names somebody else as its creator is refused, or the name ignored. In
  both cases that name takes no effect (INV-SITE-03).
- What a creation sent again answers to a person who still reads the site but may no longer create
  one. In both cases nothing is created nor changed.
- How a reference used by a site of somebody else is told apart from the one of a creation whose
  site the person no longer reads, and what the second case answers. Rule BP006-R9 says what holds
  in both.

## Open questions

None for this process.
