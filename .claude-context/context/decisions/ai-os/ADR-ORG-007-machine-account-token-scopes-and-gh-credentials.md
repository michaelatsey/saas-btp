# ADR-ORG-007 — The machine account's token carries `repo` and `workflow`; the maintainer's `gh` credentials file is denied to Claude's file tools

Status: accepted
Date: 2026-12-05
Supersedes: in ADR-ORG-006, the scopes of §2 (`public_repo` and `workflow`, and the bullet
"`public_repo` 'Limits access to public repositories.'"); the rest of ADR-ORG-006 §2 stands.
Refs: issue #245; ADR-ORG-005; ADR-ORG-006; parent #132.

## Context
ADR-ORG-006 §2 gives the machine account `michaelatse-bot` a personal access token (classic)
with the `public_repo` and `workflow` scopes. Creating that token for #245 on 2026-12-05 showed
that this combination cannot be made:

- On the classic token page, selecting `workflow` also selects `repo` and all its sub-scopes;
  when an existing token is edited, a scope already granted cannot be unselected (observed by
  the maintainer on 2026-12-05 [R1]).
- A token first created with `public_repo` alone reported `X-OAuth-Scopes: public_repo`; once
  edited to add `workflow`, it reported `X-OAuth-Scopes: repo, workflow` [R2].

`workflow` stays needed: pull requests of this repository change workflow files (ADR-ORG-006 §2,
#239). A fine-grained token stays excluded: GitHub still lists among its gaps "Using
fine-grained personal access token to contribute to repositories where the user is an outside
or repository collaborator." [S1].

#245 also records where the maintainer's own `gh` credentials are stored on the workstation:
`gh auth status` reports them in `~/.config/gh/hosts.yml`, a plain file, with the `repo` and
`workflow` scopes among others [R3]. ADR-ORG-006 §5 states that Claude Code can still reach the
maintainer's credentials from the workstation.

## Decision

### 1. The machine account's token carries `repo` and `workflow`
The machine account's token is a personal access token (classic) with the `repo` and
`workflow` scopes and an expiration date, given to Claude Code sessions as `GH_TOKEN`. Every
other part of ADR-ORG-006 §2 stands.

`repo` "Grants full access to public and private repositories including read and write access
to code, commit statuses, repository invitations, collaborators, deployment statuses, and
repository webhooks." [S2]. It does not widen what the account can reach: "A token cannot grant
additional access capabilities to a user." [S1]. The machine account owns no repository and is a
member of no organization; its only repository is this one, public, with push and without admin
(`gh api user/repos` and `gh api user/orgs` with its token on 2026-12-05 [R4]).

### 2. The maintainer's `gh` credentials file is denied to Claude's file tools
`.claude/settings.json` denies `Read(~/.config/gh/**)`. A `~/` pattern is a "Path from home
directory" [S3]; a `Read` deny rule "also blocks the Edit and Write tools on the same path" [S3].

This is a cheap layer, not a boundary: "Read and Edit deny rules apply to Claude's built-in file
tools. In a Bash command Claude Code can analyze, they also apply to redirection targets and
file commands it recognizes, such as `cat`, `head`, `tail`, `sed`, and `tee`." "In Bash, some
commands can still read or change a denied file." [S3]. A `gh` command run without `GH_TOKEN`
reads the file itself and acts as the maintainer.

## Consequences
- The token reaches whatever the machine account reaches, private repositories included. What
  bounds it is ADR-ORG-006 §1: the account collaborates on this repository only. #245's proof
  and each rotation of the token check its repository list.
- `repo` lets the token accept a repository invitation for the machine account; an invitation
  sent to it would widen its reach once accepted.
- Git operations from a session follow the token: on the workstation, git's credential helper
  for `https://github.com` is `gh auth git-credential` [R5], and a branch pushed then deleted
  under `GH_TOKEN` was recorded as created and deleted by `michaelatse-bot` (repository
  activity API, 2026-12-05, `gh` 2.96.0) [R6].
- The maintainer's credentials stay reachable from a session through Bash (§2), which ADR-ORG-006
  §5 already accepts.

## Sources
Read on 2026-12-05.

- [S1] https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens
- [S2] https://docs.github.com/en/apps/oauth-apps/building-oauth-apps/scopes-for-oauth-apps
- [S3] https://code.claude.com/docs/en/permissions
- [R1] The classic token page of `michaelatse-bot`, used by the maintainer on 2026-12-05
- [R2] `gh api user --include` run with the token through `doppler run`, header `X-OAuth-Scopes`
- [R3] `gh auth status` on the maintainer's workstation
- [R4] `gh api "user/repos?affiliation=owner,collaborator,organization_member"` and `gh api user/orgs`, run with the token
- [R5] `git config --show-origin --get-regexp '^credential\.'` in the three clones of the workstation
- [R6] `gh api "repos/michaelatsey/saas-btp/activity?ref=refs/heads/test/repo/bot-push-check-245"`
