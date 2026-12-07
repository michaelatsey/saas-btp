#!/usr/bin/env bash
#
# Tests the delivery gate of the field application (scripts/ci/mobile-delivery-needed.sh) on
# throw-away git repositories under mktemp -d: which pushes spend an EAS build, which do not, and
# what an unknown range or a missing argument gives. Nothing reaches the network.
#
#   bash scripts/ci/mobile-delivery-needed.test.sh   # from the repository root

set -euo pipefail

GATE="$PWD/scripts/ci/mobile-delivery-needed.sh"
[ -f "$GATE" ] || { echo "no such script: $GATE" >&2; exit 2; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0

repo() {
  rm -rf "$work/repo"
  git init -q -b main "$work/repo"
  git -C "$work/repo" config user.email test@example.invalid
  git -C "$work/repo" config user.name test
  mkdir -p "$work/repo/apps/mobile/src" "$work/repo/apps/web/e2e" "$work/repo/design" \
    "$work/repo/packages/api-client/src" "$work/repo/packages/identity-client/src" "$work/repo/packages/other" \
    "$work/repo/.github/workflows"
  for f in apps/mobile/src/App.tsx apps/web/e2e/rules.ts design/registry.json design/README.md \
    design/field-interface-rules.md packages/api-client/src/index.ts packages/identity-client/src/index.ts \
    packages/other/x.ts .github/workflows/ci-mobile.yml pnpm-lock.yaml; do
    echo base > "$work/repo/$f"
  done
  git -C "$work/repo" add -A
  git -C "$work/repo" commit -q -m base
}

commit() { # commit <message> <command...>: runs the command in the repository, commits everything
  local message=$1; shift
  (cd "$work/repo" && "$@")
  git -C "$work/repo" add -A
  git -C "$work/repo" commit -q -m "$message"
}

head_sha() { git -C "$work/repo" rev-parse HEAD; }

expect() { # expect <case> <build|skip> <before> <after>
  local name=$1 want=$2 before=$3 after=$4 out
  out=$(cd "$work/repo" && bash "$GATE" "$before" "$after")
  if [ "${out%%:*}" = "$want" ]; then
    echo "ok   $name: $out"
  else
    echo "FAIL $name: wanted $want, got: $out"
    failures=$((failures + 1))
  fi
}

expect_reason() { # expect_reason <case> <line pattern> <before> <after>: the whole line, as a glob
  local name=$1 want=$2 before=$3 after=$4 out
  out=$(cd "$work/repo" && bash "$GATE" "$before" "$after" 2>/dev/null)
  # shellcheck disable=SC2053 # the pattern is a glob on purpose
  if [[ "$out" == $want ]]; then
    echo "ok   $name: $out"
  else
    echo "FAIL $name: wanted $want, got: $out"
    failures=$((failures + 1))
  fi
}

one_change() { # one_change <case> <build|skip> <path>
  repo
  local before; before=$(head_sha)
  commit "change $3" sh -c "mkdir -p \"\$(dirname '$3')\" && echo changed >> '$3'"
  expect "$1" "$2" "$before" "$(head_sha)"
}

one_change "the application" build apps/mobile/src/App.tsx
one_change "the API client" build packages/api-client/src/index.ts
one_change "the identity client" build packages/identity-client/src/index.ts
one_change "the registry item" build design/registry.json
one_change "a new file in the application" build apps/mobile/src/New.tsx
one_change "the lockfile alone" skip pnpm-lock.yaml
one_change "design/README.md" skip design/README.md
one_change "the rules document" skip design/field-interface-rules.md
one_change "the web's rules measurements" skip apps/web/e2e/rules.ts
one_change "another package" skip packages/other/x.ts
one_change "the CI workflow alone" skip .github/workflows/ci-mobile.yml
one_change "a lookalike directory" skip apps/mobile-old/x
one_change "a lookalike of the registry" skip design/registry.json.bak
# Names git quotes in its line output: the gate reads them as they are.
one_change "an accented name in the application" build "apps/mobile/src/écran.tsx"
one_change "a name with a tab in a client package" build "$(printf 'packages/identity-client/src/a\tb.ts')"

# A push of two commits: the first changes the application, the last does not.
repo
before=$(head_sha)
commit "app" sh -c 'echo changed >> apps/mobile/src/App.tsx'
commit "docs" sh -c 'echo changed >> design/README.md'
expect "two commits, the first an app change" build "$before" "$(head_sha)"

repo
before=$(head_sha)
commit "delete" git rm -q apps/mobile/src/App.tsx
expect "a file deleted in the application" build "$before" "$(head_sha)"

repo
before=$(head_sha)
commit "move out" sh -c 'mkdir -p elsewhere && git mv apps/mobile/src/App.tsx elsewhere/App.tsx'
expect "a file moved out of the application" build "$before" "$(head_sha)"

repo
expect "an all-zero before" skip 0000000000000000000000000000000000000000 "$(head_sha)"
expect "an unknown before" skip 1234567890abcdef1234567890abcdef12345678 "$(head_sha)"

# Both commits known, but git cannot compare them: the after commit's apps/mobile tree is removed from
# the object store, so the comparison fails once it reaches the application's change. The gate skips
# and says why, never "no mobile change".
repo
before=$(head_sha)
commit "change the application" sh -c 'echo changed >> apps/mobile/src/App.tsx'
tree=$(git -C "$work/repo" rev-parse HEAD:apps/mobile)
rm -f "$work/repo/.git/objects/${tree:0:2}/${tree:2}"
expect_reason "a comparison git cannot make" "skip: git could not compare $before..$(head_sha): *" "$before" "$(head_sha)"

for args in "" "$(head_sha)"; do
  # shellcheck disable=SC2086
  if (cd "$work/repo" && bash "$GATE" $args >/dev/null 2>&1); then
    echo "FAIL a missing argument (${args:-none}) did not exit 2"; failures=$((failures + 1))
  else
    code=$? ; [ "$code" -eq 2 ] && echo "ok   a missing argument exits 2" || { echo "FAIL a missing argument exited $code"; failures=$((failures + 1)); }
  fi
done
set +e
(cd "$work/repo" && bash "$GATE" "$(head_sha)" 1234567890abcdef1234567890abcdef12345678 >/dev/null 2>&1); code=$?
set -e
if [ "$code" -eq 2 ]; then echo "ok   an unknown after exits 2"; else echo "FAIL an unknown after exited $code"; failures=$((failures + 1)); fi

if [ "$failures" -ne 0 ]; then
  echo "$failures case(s) failed" >&2
  exit 1
fi
echo "all cases passed"
