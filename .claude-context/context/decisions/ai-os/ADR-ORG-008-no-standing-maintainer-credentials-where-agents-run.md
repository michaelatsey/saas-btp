# ADR-ORG-008 — No standing credential of the maintainer in the distribution where agent sessions run; isolating the agents' execution environment deferred to step 4

Status: accepted
Date: 2026-12-06
Supersedes: ADR-ORG-006 §5 and its Consequence beginning "Credentials on the workstation stay
reachable"; in ADR-ORG-007, the last sentence of §2 ("A `gh` command run without `GH_TOKEN` reads
the file itself and acts as the maintainer.") and the Consequence beginning "The maintainer's
credentials stay reachable from a session through Bash"; the deny rule of ADR-ORG-007 §2 stands.
Refs: issue #368; parent #367; ADR-ORG-004; ADR-ORG-006; ADR-ORG-007.

## Context
Agent sessions work as the machine account `michaelatse-bot`, whose token reaches them as
`GH_TOKEN` through `doppler run` (ADR-ORG-006, ADR-ORG-007). They run in the maintainer's WSL
distribution, under his Linux user. ADR-ORG-006 §5 accepted that they could still reach the
maintainer's own credentials there, and ADR-ORG-007 §2 that a `gh` command run without
`GH_TOKEN` would act as the maintainer.

On 2026-12-06 the maintainer observed, in the workstation shell, that `env -u GH_TOKEN gh auth
status` reported his account `michaelatsey` with the `repo` and `workflow` scopes [R1]. He holds
the repository admin role, which ruleset 28830263 lets bypass the required approval in
pull-request mode. His personal Doppler login in the same distribution reached all his Doppler
projects, staging included. A session misled by untrusted input could therefore act as the
maintainer on GitHub and read secrets beyond what agents need.

Three ways to isolate the agents' execution environment were compared with sources: a dedicated
operating-system user with rootless Docker, Claude Code's Bash sandbox with permission deny rules,
and a development container per session [S6]. The Bash sandbox reopens the boundary for the
tests, because `docker` must run outside it; the other two need Docker set up anew for the
tests (a rootless daemon for a dedicated user, or a daemon inside the container). None of them
closes the Windows side of WSL, where interop
and automount are on by default [S5]. Unattended agents will probably not run on this
workstation.

What the tools document:
- `gh auth logout` removes the stored authentication configuration locally and does not revoke
  the token [S1]; `GH_TOKEN` takes precedence over stored credentials [S2].
- A Doppler service token gives read-only access to one config of one project by default, can be
  given an expiration, and can be stored for a directory with `doppler configure set token
  --scope` [S3].
- In the Doppler CLI source, `doppler logout` revokes the token immediately, the token stored for
  the longest matching directory wins, and `doppler configure debug` and the JSON output of
  `doppler configure` print tokens unredacted [S4].

## Decision

### 1. No standing credential of the maintainer where agent sessions run
The WSL distribution where agent sessions run holds no login of the maintainer:
- GitHub CLI is logged out of the maintainer's account. The maintainer approves and merges on
  the web, reads GitHub with the machine account's token through `doppler run`, and logs in only
  for the duration of a gesture that requires his account, then logs out.
- The maintainer's personal Doppler login is revoked there. He logs in only for the duration of a
  gesture that requires it, then logs out.

### 2. Agent sessions read one Doppler config through a service token
Agent sessions get their secrets from a Doppler service token, read-only, for `claude-code-bot`
config `prd` only, with an expiration, stored with `doppler configure set token --scope` for the
agent workspaces only. The maintainer renews it before it expires. The launch command is
unchanged: `doppler run --project claude-code-bot --config prd -- claude`, from the root of an
agent workspace.

### 3. The deny rule stays a layer
`Read(~/.config/gh/**)` stays denied in `.claude/settings.json` (ADR-ORG-007 §2), as a layer in
case a login is left behind.

### 4. What stays open, and accepted while agent sessions are supervised
- The Windows side of WSL: with interop and automount on, a process in the distribution can reach
  the Windows user's files and start Windows executables [S5].
- Sessions run as the maintainer's Linux user: what that user keeps besides the GitHub and
  Doppler logins stays readable by a session, and the Docker daemon stays reachable.
These are accepted only while every agent session is followed by the maintainer.

### 5. Isolating the execution environment is step 4
An execution environment for agents that excludes the maintainer's user and the Windows side (a
dedicated user, a dedicated distribution, a VPS or a cloud environment) is chosen at step 4 of the
agent production system, before any agent session runs without supervision. The comparison of
options is its starting point [S6].

### 6. Implementation
The logouts, the service token and the launch procedure are #368; its proof comment records the
checks from an agent session [R2].

## Consequences
- From an agent session, GitHub CLI knows no account of the maintainer: only `GH_TOKEN`, the
  machine account's token, authenticates it, and git's credential helper `gh auth git-credential`
  follows it [R2].
- From an agent session, the only Doppler credential is the service token, which sees one
  project, `claude-code-bot`, and one config, `prd` [R2].
- A `git push` or a `gh` command the maintainer runs himself in the distribution, outside an
  agent session, fails until he logs in for that gesture.
- Adding an agent workspace means storing the service token for it; renewing the token before it
  expires is a maintainer's gesture.
- `doppler configure debug` and `doppler configure --json` are never run in an agent session, nor
  pasted anywhere: they print tokens in clear [S4].
- The logged-out GitHub CLI token stays valid until revoked on GitHub [S1]; revoking it is the
  maintainer's gesture.
- Agent sessions stay supervised until step 4 provides an isolated execution environment.

## Alternatives considered
- Choosing now between a dedicated operating-system user, Claude Code's Bash sandbox and a
  development container [S6]: each costs a Docker setup on the workstation, none closes the
  Windows side of WSL, and the workstation is probably not where unattended agents will run.
  Deferred to step 4.
- Keeping the maintainer's logins and relying on deny rules and the auto-mode classifier
  (ADR-ORG-006 §5, ADR-ORG-007 §2): a deny rule is not a boundary for Bash, and a login left in
  place lets a misled session act as the repository admin.

## Sources
Read on 2026-12-06.

- [S1] https://cli.github.com/manual/gh_auth_logout
- [S2] https://cli.github.com/manual/gh_help_environment
- [S3] https://docs.doppler.com/docs/service-tokens
- [S4] DopplerHQ/cli, branch `master`: `pkg/cmd/login.go`, `pkg/configuration/config.go`,
  `pkg/printer/config.go`
- [S5] https://learn.microsoft.com/windows/wsl/wsl-config#wslconf
- [S6] https://github.com/michaelatsey/saas-btp/issues/368#issuecomment-7464698880
- [R1] `env -u GH_TOKEN gh auth status` in the workstation shell, 2026-12-06
- [R2] https://github.com/michaelatsey/saas-btp/issues/368#issuecomment-7465036986
