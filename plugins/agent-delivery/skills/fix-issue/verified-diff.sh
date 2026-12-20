#!/usr/bin/env bash
#
# The fingerprint of what step 6 verified (issue #494), so that step 7 runs step 6 again only
# when the work tree changed since its latest output.
#
#   verified-diff.sh record <output>   stores the work tree's fingerprint in <output>.verified
#   verified-diff.sh check <output>    compares the work tree with that fingerprint
#
# The fingerprint is a SHA-256 of the commit HEAD names and of `git diff HEAD`, with every
# untracked, non-ignored file marked intent-to-add first (`git add -N`, as step 7 does), so
# that a new file's content counts and an ignored one does not. A new commit changes it,
# even with the same files: a rebase changes what was verified.
#
# Exit: 0 recorded, or unchanged; 1 changed; 2 on usage, a missing output or fingerprint, or
# outside a git work tree.

set -uo pipefail

die() { echo "verified-diff: $*" >&2; exit 2; }

[ $# -eq 2 ] || die "usage: verified-diff.sh <record|check> <output>"
cmd="$1"; out="$2"
case "$cmd" in record|check) ;; *) die "unknown command: $cmd (record or check)" ;; esac

top="$(git rev-parse --show-toplevel 2> /dev/null)" || die "not inside a git work tree"

fingerprint() {
  local head
  head="$(git -C "$top" rev-parse --verify HEAD 2> /dev/null)" || return 1
  git -C "$top" ls-files -z --others --exclude-standard \
    | xargs -0 -r git -C "$top" add --intent-to-add -- || return 1
  { printf '%s\n' "$head"
    git -C "$top" diff HEAD --binary --no-color --no-ext-diff --no-textconv || return 1
  } | sha256sum | cut -d' ' -f1
}

fp="$(fingerprint)" && [ -n "$fp" ] || die "cannot compute the work tree's fingerprint"

case "$cmd" in
  record)
    [ -f "$out" ] || die "no step 6 output at $out"
    printf '%s\n' "$fp" > "$out.verified" || die "cannot write $out.verified"
    echo "verified-diff: fingerprint of the work tree recorded with $out" ;;
  check)
    [ -s "$out.verified" ] || die "no fingerprint recorded with $out: run step 6 again"
    if [ "$(cat "$out.verified")" = "$fp" ]; then
      echo "verified-diff: unchanged since $out"; exit 0
    fi
    echo "verified-diff: changed since $out: run step 6 again"; exit 1 ;;
esac
