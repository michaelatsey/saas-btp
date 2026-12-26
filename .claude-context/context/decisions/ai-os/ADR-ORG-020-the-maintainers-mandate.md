# ADR-ORG-020 — The maintainer's mandate: what is delegated once, and what still asks for him

Status: accepted
Date: 2026-12-26
Supersedes: ADR-ORG-004 §3 in part (the maintainer reads every pull request before merging it), for
the pull requests that §2 lets him merge on their sheet. ADR-ORG-004 §4, ADR-ORG-008, ADR-ORG-009
and ADR-ORG-018 stay in force.
Refs: issue #548; parent #367; #371 (measures); ADR-ORG-004; ADR-ORG-008; ADR-ORG-009;
ADR-ORG-018; atseandco/agent-delivery#47, #48 and #49.

## Context
In December 2026, up to the 25th, 115 pull requests were merged, up to 17 in a day. The records of
#371 give 1,542 minutes of the maintainer's time on 64 issues: 449 to read and merge, 345 to
decide, 205 to relay and recover, 498 for gestures. Most of what he is asked is not a decision.

On 2026-12-26 he validated a target in which he delegates once, within limits, and in which merging
is the only step that asks for him at every change.

## Decision

### 1. One systematic stop
Merging is the only step that waits for the maintainer at every change. He is asked besides only
for:
- investing in a product, or in a request outside the scope of one;
- a business rule that no document settles, and the documents that carry it: he accepts them by
  merging their pull request (ADR-ORG-018);
- a protected path (ADR-ORG-009 §4), a security setting, a secret, a spending, an external account;
- an irreversible action, and the first opening of a product in production;
- a disagreement that the rules of the reviews leave to him.

Everything else advances without him. What a document already settles is not asked again: it is
cited. A request to him holds the question, the options, a recommendation and what waits for it.

### 2. Merging on a sheet
For each pull request that is ready, a script writes a sheet without AI: its class (ADR-ORG-009
§3), its checks, its reviews, its issue, and what is written under "To weigh before merging".

The maintainer may merge on the sheet, without reading the diff, when all of these hold:
- the class is 1, 2 or 3;
- no file is in a sensitive or a critical area of the repository's profile;
- every required check has passed, and both reviews ended with nothing left open;
- nothing is written under "To weigh before merging", and the pull request is not a draft.

Otherwise he reads the diff. A fact that the script cannot read counts against the sheet. The sheet
says which of the two applies, and why. He may always read the diff.

### 3. Levels of autonomy
| Level | Who acts |
|---|---|
| A0 | the maintainer, by hand |
| A1 | the system prepares, the maintainer does it |
| A2 | the system does it once the maintainer has said yes |
| A3 | the system does it alone and reports it |
| A4 | the system does it alone and speaks of exceptions only |

The levels on the date of this record, for every product:

| Operation | Level | Goes up when |
|---|---|---|
| Say where the work stands | A3 | — |
| Design, breakdown into issues | A2 | — |
| Change, tests, reviews, pull request | A3 once launched | — |
| Launch a run | A1 | A2 with agent-delivery#48; A3 with #49, in an isolated environment only (ADR-ORG-008 §5) |
| Merge | A1 | not by this record (ADR-ORG-009 §5) |
| Deliver to staging after a merge | A4 | — |
| Proof, minutes and clean-up after a merge | A1 | A2 with agent-delivery#47 |
| Production | A0 | a later record |

A level that this table announces is reached when the named issue is delivered and pinned by the
product. Any other rise is a new record. A level goes down at once, on the maintainer's word or
when a guard has been bypassed.

### 4. Limits that no level lifts
- The bounds of the profile: attempts, duration, work in progress, and spending when it is bounded.
- An exhausted quota makes the work wait; it never removes a review or replaces a model in silence.
- An item that waits for the maintainer does not stop the others.
- GitHub holds what was decided and done; no decision lives only in a conversation.

### Scope
Every repository whose profile the plugin reads. In a repository whose paths are all protected,
such as `atseandco/cloud-platform`, no pull request can be merged on its sheet.

## Consequences
- A defect that only a reading of the diff would have shown can reach `main` in classes 1 to 3: the
  cost accepted. The ten first pull requests merged on their sheet are looked at again, with the
  corrections and reverts that followed them; the rule of §2 is withdrawn if one defect of security
  or of data escaped that way.
- Until agent-delivery#47 is pinned there is no sheet: the maintainer reads the diff.
- The maintainer's absence delays the merges and what depends on them, not the rest.

## Alternatives considered
- Automatic merge of classes 1 to 3: the evidence of ADR-ORG-009 §5 does not exist yet.
- The class alone, without the sensitive areas: most application code is in class 3, access control
  included.
- One level for a whole product: launching a run and touching production do not carry the same risk.
