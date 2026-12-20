# ADR-ORG-015 — Agents act in ATSE & Co's repositories through a GitHub App, with one-hour tokens minted on the workstation

Status: accepted
Date: 2026-12-20
Supersedes: nothing. ADR-ORG-006 §1 and §2 keep governing this repository until it moves.
Refs: issue #459; parent #458; ADR-ORG-005; ADR-ORG-006; ADR-ORG-007; ADR-ORG-008; ADR-ORG-009.

## Context
Agents work in this repository as the machine account `michaelatse-bot`, a collaborator of this
repository only, through a token read from Doppler (ADR-ORG-006, ADR-ORG-007, ADR-ORG-008). The
organization `atseandco` holds the private repository `atseandco/cloud-platform`, whose first
issue has an agent write OpenTofu code and the workflows that plan and apply it. A second machine
account, or the same one invited to the organization, would hold a long-lived token that reaches
every repository it is invited to, with an organization seat.

What GitHub documents [S1] [S2] [S3] [S4] [S5]:
- An installation token of a GitHub App expires after one hour, and its request can narrow it to
  some repositories and permissions; it cannot exceed the App's permissions.
- The request is signed by a JWT, RS256, that lives 10 minutes at most; its issuer is the App's
  client ID or app ID, the client ID recommended.
- Private keys do not expire and must be revoked by hand; an App can hold several, to rotate
  without downtime; storing the key in a sign-only key vault is recommended.
- An installation token serves git over HTTP as the password of `x-access-token`, with the
  "Contents" permission; "Workflows" is needed to change the files under `.github/workflows`.
- Since 2026, new installation tokens have the stateless format `ghs_<app id>_<JWT>`, far longer
  than the 40 characters of the former one [S6].
- An App's owner can suspend it for an installation, which then reaches no resource of that
  account [S7].

GitHub permissions do not separate pushing a branch from merging a pull request: what keeps an
App from merging is the ruleset of `main`, not its permissions.

## Decision

### 1. One GitHub App for the agents of the organization
The App `atseandco-dev-agents` (App ID 6290214), owned by `atseandco`, webhook inactive, no user
authorization, installable on that account only, holds the repository permissions Contents,
Issues, Pull requests and Workflows in read and write and Metadata in read, and no organization or
account permission. It is installed on the repositories where agents work, through "Only select
repositories": `atseandco/cloud-platform` today. It is in no ruleset's bypass list.

### 2. What keeps it from merging, administering and applying
- `main` of each repository it is installed on is protected by a ruleset with "Restrict updates",
  whose only bypass actor is the repository admin, for pull requests only: the App pushes branches
  and opens pull requests, and cannot update `main`, merge included. This is checked on each
  repository before the App works in it, by an attempt that must be refused.
- Credentials that change infrastructure live only in a deployment environment whose branch policy
  names `main` alone. Any secret a pull request's workflow can read is reachable by an agent that
  can change workflows, so none of them is useful to an attacker.
- No administration permission: rulesets, settings and environments are out of its reach.

### 3. Tokens minted on the workstation, for one repository, for one hour
- The client ID, the installation ID and the private key live in the Doppler project
  `atseandco-dev-agents`, config `prd`. The key was entered there without being displayed, and its
  downloaded file deleted.
- An agent workspace of an ATSE & Co repository reads that config through a read-only Doppler
  service token with an expiration date, stored for that workspace only (ADR-ORG-008 §2). The
  maintainer's Doppler login is used only for the gesture that creates or renews it
  (ADR-ORG-008 §1).
- `.claude/identity/github-app-token.sh` signs the JWT with the client ID as issuer, requests a
  token restricted to the work tree's repository and to the five permissions above, refuses any
  answer wider than requested, caches it outside the work tree (mode 0600, directory 0700), and
  replaces it once less than 10 minutes remain. It serves git as its credential helper and `gh`
  through `.claude/identity/bin/gh`, and sets the commit author to the App's bot account. It never
  prints the key nor passes it on a command line.
- `review.sh scan` recognizes a token of the current format before any input reaches a reviewer.

### 4. Rotation and revocation
- Rotation: the maintainer generates a second key in the App's settings, replaces
  `GITHUB_APP_PRIVATE_KEY` in Doppler, checks that a token is minted, then deletes the old key.
  Rotation is due if the key may have been read outside Doppler, and at least once a year.
- Revocation, from fastest: suspend the App's installation; revoke the workspace's Doppler service
  token; delete the key. A minted token stays valid until it expires, one hour at most.

### 5. What does not change
- This repository keeps `michaelatse-bot` (ADR-ORG-006 §1 and §2) until it moves to the
  organization; moving it makes the App its identity in a decision of its own.
- ADR-ORG-008 applies: the key is the agents' credential, not the maintainer's, and no login of the
  maintainer stays where agent sessions run.
- The deny rules of ADR-ORG-005 stay a layer.
- ADR-ORG-009 §4 (protected paths) applies in each repository through its profile, which #460
  introduces; until then, an agent session in an ATSE & Co repository is followed by the
  maintainer and does not run `/fix-issue`.

## Consequences
- In an ATSE & Co repository, an agent's token reaches that repository alone, with no
  administration permission, and expires within the hour; a leaked token is worth one hour.
- The private key is reachable from an agent session, which can read its workspace's Doppler
  config: whoever controls a session can mint tokens until the key is rotated or the installation
  suspended. Signing without exposing the key to agent sessions (a sign-only key vault) is step 4
  of the agent production system, with the isolated execution environment of ADR-ORG-008 §5.
- Commits and pull requests appear as `atseandco-dev-agents[bot]`; the maintainer still approves
  and merges.
- Adding a repository means installing the App on it, protecting its `main` as in §2, and storing
  the service token for its agent workspace.

## Alternatives considered
- A second machine account in the organization: a long-lived token over every repository it is
  invited to, a seat, and a credential to rotate by hand.
- `michaelatse-bot` invited to the organization: the same token would reach this repository and
  the organization's, against the isolation ADR-ORG-006 chose.
- The App's key in a sign-only key vault now: needs the isolated execution environment of step 4
  to protect the vault's own credential.

## Sources
Read on 2026-12-20.

- [S1] https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app
- [S2] https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-json-web-token-jwt-for-a-github-app
- [S3] https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/managing-private-keys-for-github-apps
- [S4] https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/authenticating-as-a-github-app-installation
- [S5] https://docs.github.com/en/apps/creating-github-apps/registering-a-github-app/choosing-permissions-for-a-github-app
- [S6] https://github.blog/changelog/2026-10-02-stateless-github-app-installation-tokens-rolled-out/
- [S7] https://docs.github.com/en/apps/maintaining-github-apps/suspending-a-github-app-installation
- [R1] The App's creation, installation, ruleset and Doppler gestures: https://github.com/michaelatsey/saas-btp/issues/459#issuecomment-7853818161
