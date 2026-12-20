#!/usr/bin/env bash
# Tests .claude/skills/fix-issue/verified-diff.sh (issue #494): the fingerprint of what step 6
# verified, so that step 7 runs step 6 again only when the work tree changed since its latest
# output. Every repository lives under mktemp -d.
#
#   bash .claude/skills/fix-issue/verified-diff.test.sh   # from the repository root
set -u
VD="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)/.claude/skills/fix-issue/verified-diff.sh"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }
vd() { local rc=0; ( cd "$Rp" && bash "$VD" "$@" ) > "$W/out" 2>&1 || rc=$?; echo "$rc"; }

Rp="$W/repo"; O="$W/scratch/verify-1.txt"; mkdir -p "$Rp" "$W/scratch"
git -C "$Rp" init -q -b main
git -C "$Rp" config user.email t@example.invalid; git -C "$Rp" config user.name t
printf 'ignored.log\n' > "$Rp/.gitignore"; printf 'a\n' > "$Rp/a.txt"
git -C "$Rp" add -A; git -C "$Rp" commit -qm init
printf 'b\n' > "$Rp/a.txt"; echo "tests passed" > "$O"

# 1. record, then check on the same tree: unchanged
expect "record" 0 "$(vd record "$O")"
ok "record: fingerprint stored next to the output" '[ -s "$O.verified" ]'
expect "check, nothing changed" 0 "$(vd check "$O")"
expect "check again: the record is not consumed" 0 "$(vd check "$O")"
# 2. a tracked file changed: changed; changed back: unchanged
printf 'c\n' > "$Rp/a.txt"
expect "tracked file changed" 1 "$(vd check "$O")"
printf 'b\n' > "$Rp/a.txt"
expect "tracked file changed back" 0 "$(vd check "$O")"
# 3. a new, untracked file counts; an ignored one does not
printf 'x\n' > "$Rp/ignored.log"
expect "ignored file added" 0 "$(vd check "$O")"
printf 'n\n' > "$Rp/new.txt"
expect "untracked file added" 1 "$(vd check "$O")"
expect "record with the new file" 0 "$(vd record "$O")"
printf 'm\n' > "$Rp/new.txt"
expect "the new file's content changed" 1 "$(vd check "$O")"
printf 'n\n' > "$Rp/new.txt"
# 4. a staged change counts like an unstaged one
git -C "$Rp" add a.txt
expect "staging alone changes nothing" 0 "$(vd check "$O")"
printf 'd\n' > "$Rp/a.txt"; git -C "$Rp" add a.txt
expect "staged change" 1 "$(vd check "$O")"
printf 'b\n' > "$Rp/a.txt"; git -C "$Rp" add a.txt
# 5. a new commit changes the fingerprint, even with the same files (a rebase, a commit)
git -C "$Rp" add -A; git -C "$Rp" commit -qm work
expect "HEAD moved" 1 "$(vd check "$O")"
# 6. errors: no record, no output, outside a work tree, usage
rm -f "$O.verified"
expect "no record" 2 "$(vd check "$O")"
ok "no record: says so" 'grep -qF "no fingerprint" "$W/out"'
expect "record of a missing output" 2 "$(vd record "$W/scratch/none.txt")"
rc=0; ( cd "$W/scratch" && bash "$VD" record "$O" ) > "$W/out" 2>&1 || rc=$?
expect "outside a work tree" 2 "$rc"
expect "no argument" 2 "$(vd)"
expect "unknown command" 2 "$(vd compare "$O")"

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
