#!/usr/bin/env bash
#
# The check that apps/web's stylesheet is what `shadcn add` installs from the theme's registry item,
# locally and in CI (ADR-ARCH-063):
#
#   scripts/ci/check-web-theme.sh
#
# Run from the repository root, after `pnpm install --frozen-lockfile`. It builds the registry
# (design/registry.json) with `shadcn build`, installs its theme item into apps/web with
# `shadcn add`, and fails when that leaves apps/web different from the git index, or leaves a file
# git does not track there: a value of the item changed without installing it, or a value installed
# then edited by hand in the stylesheet. A value written in the stylesheet that the item does not
# hold, which `shadcn add` would leave in place, is the unit test tests/theme/single-source.test.ts.
#
# The comparison is against the index: in CI, a fresh checkout, the index is the commit under test.
# Locally, stage apps/web before running the check. `shadcn add` contacts the shadcn registry
# (`Checking registry.`), so the check needs network access.

set -euo pipefail

fail() { echo "::error::$1" >&2; exit 1; }

[ -f pnpm-workspace.yaml ] || fail "Run this script from the repository root."

pnpm --filter @saas-btp/web run theme:install

if ! git diff --quiet -- apps/web; then
  git --no-pager diff --stat -- apps/web >&2
  git --no-pager diff -- apps/web >&2
  fail "apps/web differs from what shadcn add installs from design/registry.json: edit the item, then run 'pnpm --filter @saas-btp/web run theme:install'."
fi

untracked="$(git ls-files --others --exclude-standard -- apps/web)"
if [ -n "$untracked" ]; then
  echo "$untracked" >&2
  fail "shadcn add left files git does not track in apps/web."
fi

echo "apps/web's stylesheet is what shadcn add installs from design/registry.json."
