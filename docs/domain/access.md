---
id: domain-access
status: validated
validated_by: michaelatsey
validated_on: 2026-12-29
applies: [ADR-PROD-002, ADR-ARCH-031, ADR-ARCH-042, ADR-ARCH-095]
---

# Access domain

The people, companies and workspaces of the product, the three relations that tie them
(ownership, membership and access), and the roles that say what a person may do. Every business
process that creates, reads or changes one of these concepts references the invariants below by
their identifier; it never restates them.

This file holds what several processes share. A rule that only one process uses stays in that
process's `process.md`.

Bounded context: Access owns every concept below except the person, whom the identity provider
establishes, and the person's account, with its contacts and stronger factor, which belong to the
Identity context of the platform (ADR-ARCH-042 decision 4; section Identity). The workspace is the
tenant: other modules isolate their data by workspace.
Access also owns the list of permissions and the roles; what the act behind a permission means
belongs to the context that performs it (ADR-ARCH-095).

## Concepts

| Concept | Meaning |
|---|---|
| Person | Someone who has authenticated with the platform. |
| Profile | How the product knows a person: the anchor every ownership, membership and access refers to. It records no business fact of its own. |
| Organization | A client company, as declared by the person who founded it. Its status is Declared or Verified. |
| Workspace | An autonomous operational space of an organization: an agency, a region, an activity. Its team does not necessarily see the data of the organization's other workspaces. |
| Ownership | The relation saying to whom an organization belongs. It gives the Owner role (INV-ACCESS-12), never access to a workspace. |
| Organization membership | The relation saying who belongs to the organization's people. It is not an authorization. |
| Workspace access | The relation saying who takes part in a workspace. Without it, nobody acts there, whatever their role; by itself, it does not say which acts a person may do. |
| Permission | One act that a person may do, such as creating a site. It is asked either of a workspace or of the whole organization, never of both. |
| Role | A named set of permissions. The product offers four: Owner, Administrator, Authorized works manager (« conducteur autorisé ») and Collaborator. What each allows is in ADR-ARCH-095 section 2. |
| Role held | The relation saying which role a person holds in an organization. |
| Administering role | The Administrator role, and any role that allows giving roles. |
| Function | What a person does in the company, such as « chef de chantier »: a word shown beside their name. It gives no right. |

A relation is **current** from its creation until it is ended. Ending a relation keeps the record
that it existed.

```mermaid
flowchart TD
  P["Person, through their profile"]
  O["Organization"]
  W["Workspace"]
  P -->|"owns (ownership)"| O
  P -->|"belongs to (membership)"| O
  P -->|"takes part in (access)"| W
  P -->|"holds in O (role held)"| R["Role"]
  R -->|"allows 0..N"| A["Permission"]
  O -->|"holds 1..N"| W
```

## Invariants

- **INV-ACCESS-01** — A person has at most one profile. A person has one as soon as they take part
  in any ownership, membership or access, and every such relation refers to the person through it.
- **INV-ACCESS-02** — From its founding on, an organization has exactly one current owner, at all
  times.
- **INV-ACCESS-03** — From its founding on, an organization holds at least one workspace. No process
  ends a workspace yet.
- **INV-ACCESS-04** — A workspace belongs to exactly one organization, for its whole life. Its name
  is unique among the workspaces of that organization; two organizations may use the same name.
- **INV-ACCESS-05** — Ownership, membership and access are three distinct relations. None is
  derived from another: owning an organization, belonging to it or holding a role in it never, by
  itself, lets a person act in a workspace. A member with no current access can act in no workspace,
  and that is a coherent state, not a defect.
- **INV-ACCESS-06** — A person holds at most one current membership per organization.
- **INV-ACCESS-07** — A person holds at most one current access per workspace. Every access can be
  ended.
- **INV-ACCESS-08** — An organization is created Declared. It becomes Verified only through
  verification (BP-009). Nobody's claim to represent a company is checked at founding
  (ADR-PROD-002).
- **INV-ACCESS-09** — A person learns that an organization, one of its workspaces or one of its
  relations exists only through a current relation of their own (ownership or membership for the
  organization, access for a workspace), or through an invitation addressed to them (BP-003). To
  everyone else, an organization is invisible, its existence included. The one thing a creation
  may reveal is that a reference it carries is already in use, never what uses it.

INV-ACCESS-10 and INV-ACCESS-11 are in section Identity.

### What a person may do

Decided by ADR-ARCH-095.

- **INV-ACCESS-12** — The current owner of an organization holds the Owner role through the ownership
  itself. Nobody assigns it, gives it or withdraws it; it moves with the ownership. As an
  organization always has one current owner (INV-ACCESS-02), someone can always administer it.
- **INV-ACCESS-13** — Any other person holds at most one role in an organization, and only while they
  are a current member. The role ends with the membership, and so does every access they have to a
  workspace of that organization. Joining again restores nothing.
- **INV-ACCESS-14** — A person does an act in a workspace only with both a current access to it and a
  role that allows the act. They do an act on the whole organization only with a role that allows it, held
  in that organization. A withdrawal holds at once.
- **INV-ACCESS-15** — Nobody gives, changes or withdraws a role that has a permission their own role
  does not have, by an invitation included, nor withdraws from the organization a person who holds
  one.
- **INV-ACCESS-16** — Only the current owner gives an administering role, by an invitation included,
  changes a role into or out of one, withdraws one, or withdraws from the organization a person who
  holds one. Nobody touches the owner's role, membership or access by managing members.
  Transferring the ownership, and deleting the organization the day a process does it, are the
  owner's alone.
- **INV-ACCESS-17** — Each role given, changed or withdrawn leaves a trace that is never changed: who
  did it, for whom, which role, when.
- **INV-ACCESS-18** — Reading follows the site. Belonging to an organization does not give the data of all
  its sites: the owner and the administrators read every site, the others read the sites given to
  them. How a site is given, and what the owner and the administrators read of a workspace they have no
  access to, are settled by #609, before a person other than the founder can join an organization.

## Identity

A person's account, its contacts and its stronger factor sit outside Access: they belong to the
Identity context of the platform (ADR-ARCH-042 decision 4). An account's contacts and stronger
factor are its means of authentication; BP-002 is the process that creates and changes them. The
identity provider establishes who a person is, and Access knows a person only through their
profile: it owns no account and none of the facts below, and reads them, through the levels of
INV-ACCESS-11, when a process requires a level.

| Concept | Meaning |
|---|---|
| Account | What lets a person sign in to the platform: their contacts and, if they registered one, their stronger factor. For the platform an account is one person; it cannot tell two accounts of the same human apart. A recovery keeps the account, so the person keeps their profile and every relation. |
| Contact | A phone number or an e-mail address of an account, at which the person receives what proves that they control it. Whoever controls a contact can sign in with it. |
| Confirmed contact | A contact whose control the person proved when it entered the account. It proves control of a phone number or an e-mail address, never a civil identity. |
| Stronger factor | A means of authentication of an account other than its contacts, which does not depend on a contact being reachable. A person may register one; none is required. Its form is not decided here. |

- **INV-ACCESS-10** — A contact belongs to at most one account at a time.
- **INV-ACCESS-11** — A process can require one of these identity levels, from the lowest:
  1. **Confirmed contact**: the person is signed in, and their account holds at least one
     confirmed contact. This is the level BP001-D1 requires.
  2. **Stronger authentication**: in addition, the person has proved their account's stronger
     factor for the operation that requires it, just before it. It is proved for one
     operation, never held for a session.

  A requirement is met by the level it names or a higher one. A process that requires stronger
  authentication of a person whose account has no stronger factor refuses the operation until
  one is registered, unless that process states otherwise. No level of verified civil identity
  exists: no process requires one.

## Who produces what

| Concept or relation | Created by | Changed or ended by |
|---|---|---|
| Profile | The first process in which the person takes part in a relation (BP-001, BP-004) | — |
| Organization | BP-001 | BP-009 (status) |
| Workspace | BP-001 (the first), BP-007 (others) | — |
| Ownership | BP-001 | BP-008 |
| Organization membership | BP-001 (the founder), BP-004 (others) | BP-005 |
| Workspace access | BP-001 (the founder, first workspace), BP-004, BP-007 | BP-005 |
| Role held | BP-004 (the role named by the invitation, BP-003), BP-010 | BP-010 (given, changed, withdrawn), BP-005 (with the membership), BP-008 (at a transfer) |
| Account | BP-002 | BP-002 (its contacts and stronger factor; ended only by a recovery that takes its contact) |
| Contact | BP-002 | BP-002 |
| Stronger factor | BP-002 | BP-002 |

The Owner role has no line: it comes with the ownership (INV-ACCESS-12). BP-010 is « Give, change and
withdraw a role ». The product alone changes what an offered role allows; a company's own roles come after
the pilot (ADR-ARCH-095 section 3).
