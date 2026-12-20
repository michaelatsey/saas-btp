# Agent identity in ATSE & Co's repositories

Agents act in the repositories of the `atseandco` organization as the GitHub App
`atseandco-dev-agents` (ADR-ORG-015, issue #459), installed on `atseandco/cloud-platform` only.
This repository keeps its own identity, the machine account `michaelatse-bot` (ADR-ORG-006,
ADR-ORG-008), until it moves.

- `github-app-token.sh`: mints the App's installation tokens for the repository of the work tree
  it runs in, caches them outside it and renews them; serves git as a credential helper, and sets
  the commit author to the App's bot account (`setup`). Usage and behaviour: its header.
- `bin/gh`: runs `gh` with a fresh token at each call. The repository's `.gitignore` ignores
  `bin/`: this file was added with `git add -f`, and a new file next to it needs the same.
- `github-app-token.test.sh`: its tests, against a fake Doppler and a fake GitHub.

## What the workstation holds

- The Doppler project `atseandco-dev-agents`, config `prd`: `GITHUB_APP_CLIENT_ID`,
  `GITHUB_APP_INSTALLATION_ID`, `GITHUB_APP_PRIVATE_KEY`. The key exists only there.
- A read-only Doppler service token for that config, with an expiration date, stored with
  `doppler configure set token --scope` for the agent workspace `~/workspace/products/cloud-platform-dv1`
  only. The maintainer renews it before it expires, with his Doppler login for the gesture only
  (ADR-ORG-008 §1).
- No login of the maintainer in GitHub CLI or Doppler (ADR-ORG-008 §1).

## Set up a `cloud-platform` agent workspace, once

`<saas-btp>` is a clone of this repository at an up-to-date `main`. The workspace starts empty.

```bash
cd ~/workspace/products/cloud-platform-dv1 \
  && git init -q -b main \
  && git remote add origin https://github.com/atseandco/cloud-platform.git \
  && bash <saas-btp>/plugins/agent-delivery/identity/github-app-token.sh setup \
  && git fetch -q origin \
  && git checkout -q -B main origin/main \
  && git log --oneline -1
```

`setup` prints the repository and the bot account it commits as. `git config --local --list`
then shows an empty `credential.helper`, which resets the helpers set outside the work tree
(the maintainer's, a desktop credential manager) so that none of them is asked, then
`credential.https://github.com.helper`, `user.name` and `user.email`; no token is written to the
git configuration or the work tree.

## Launch a session

```bash
cd ~/workspace/products/cloud-platform-dv1 \
  && env -u GH_TOKEN -u GITHUB_TOKEN \
     PATH="<saas-btp>/plugins/agent-delivery/identity/bin:$PATH" \
     claude
```

From the workspace root, as for the agent sessions of this repository (ADR-ORG-008 §2). `gh`
resolves to `bin/gh`, which mints or reuses a token for `atseandco/cloud-platform` at each call;
git asks the credential helper on each push or fetch. A session longer than one hour keeps
working: a token with less than 10 minutes left is replaced. Until #460, `/fix-issue` does not
run in `cloud-platform`: the session is followed by the maintainer.

## Rotate or revoke

ADR-ORG-015 §4. In short: generate a second key in the App's settings, replace
`GITHUB_APP_PRIVATE_KEY` in Doppler, check that a token is minted, then delete the old key in
the App's settings. To cut the agents off at once: suspend the App's installation, or revoke the
workspace's Doppler service token.
