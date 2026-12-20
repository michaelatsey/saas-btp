#!/usr/bin/env bash
# Tests for review.sh (fix-issue agreement review, issue #135). Every fixture is built at
# runtime in a temporary directory outside the repository; two tests create, then remove,
# one file in the repository to show that the write guard sees it.
#
#   bash .claude/skills/fix-issue/review.test.sh      # from the repository root
#
# Fake secret values are assembled at runtime, so that this file passes its own scan.
set -u
REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
R="$REPO/.claude/skills/fix-issue/review.sh"
W="$(mktemp -d)"; F="$W/fixtures"; mkdir -p "$F"
export RUN_LOG_DIR="$W/runlog"   # keep the run record log of the tests out of the repository (#371)
made_codex_dir=0; made_fixtures=0; made_worktree=0
cleanup() {
  rm -f "$REPO/review-guard-fixture.tmp" "$REPO/rel-out.json" "$REPO/guard-record" "$REPO/review-ids-fixture.ids" \
    "$REPO/review-mark-fixture.in" "$REPO/review-mark-fixture.in.markers"
  [ "$made_fixtures" -eq 1 ] && rm -f "$REPO/.env.review-fixture" "$REPO/review-copy-fixture.tmp" "$REPO/review-link-fixture.tmp"
  [ "$made_codex_dir" -eq 1 ] && rm -rf "$REPO/.codex"
  [ "$made_worktree" -eq 1 ] && { git -C "$REPO" worktree remove --force "$W/wt" 2>/dev/null; git -C "$REPO" worktree prune; }
  rm -rf "$W"
}
trap cleanup EXIT
pass=0; fail=0
expect() { # name expected_exit actual_exit
  if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi
}

cat > "$F/convention-blocking.json" <<'EOF'
{
  "verdict": "block",
  "summary": "Fixture: a blocking finding whose only basis is a convention.",
  "blocking_findings": [
    {
      "title": "The plan does not cite the provider documentation",
      "detail": "CLAUDE.md requires reading the provider's current documentation before wiring an external service.",
      "location": "Plan, opening paragraph",
      "basis": { "kind": "convention", "reference": "CLAUDE.md, Working rules" },
      "priority": "P1",
      "trigger": "The service is wired.",
      "consequence": "A configuration from memory.",
      "regression": false,
      "recommendation": "Cite the documentation read.",
      "escalation": null
    }
  ],
  "verification_obligations": [],
  "resolutions": [],
  "non_blocking_findings": [],
  "read_markers": []
}
EOF
cat > "$F/verdict-disagrees.json" <<'EOF'
{
  "verdict": "approve",
  "summary": "Fixture: verdict approve while a blocking finding is listed.",
  "blocking_findings": [
    {
      "title": "Done when item 2 is not addressed",
      "detail": "The plan has no step for it.",
      "location": null,
      "basis": { "kind": "requirement", "reference": "Issue Done when, item 2" },
      "priority": "P1",
      "trigger": "Any run of the change.",
      "consequence": "Done when item 2 is not met.",
      "regression": false,
      "recommendation": "Add a step.",
      "escalation": null
    }
  ],
  "verification_obligations": [],
  "resolutions": [],
  "non_blocking_findings": [],
  "read_markers": []
}
EOF
cat > "$F/valid-approve.json" <<'EOF'
{
  "verdict": "approve",
  "summary": "Fixture: a valid, consistent approval.",
  "blocking_findings": [],
  "verification_obligations": [],
  "resolutions": [],
  "non_blocking_findings": [],
  "read_markers": []
}
EOF

# 1. check: blocking finding based on a convention -> invalid (5)
bash "$R" check "$F/convention-blocking.json" >"$W/1.log" 2>&1; expect "check convention-blocking" 5 $?
# 2. check: verdict disagrees with blocking_findings -> inconsistent (5)
bash "$R" check "$F/verdict-disagrees.json" >"$W/2.log" 2>&1; expect "check verdict-disagrees" 5 $?
# 3. check: valid and consistent -> 0
bash "$R" check "$F/valid-approve.json" >"$W/3.log" 2>&1; expect "check valid-approve" 0 $?

# 4. scan: an input holding a fake GitHub token -> 3, and the value is not printed
tok="ghp_$(printf 'a%.0s' $(seq 36))"
printf '## Issue\nsome text\nGH_TOKEN=%s\n' "$tok" > "$W/secret.in"
bash "$R" scan "$W/secret.in" >"$W/4.log" 2>&1; expect "scan fake secret" 3 $?
if grep -q "$tok" "$W/4.log"; then echo "FAIL scan printed the value"; fail=$((fail+1)); else echo "PASS scan did not print the value"; pass=$((pass+1)); fi

# 4b. scan and codex: one fake value per shape, each built at runtime; each stops before codex
rep() { printf "$1%.0s" $(seq "$2"); }
declare -A SHAPES=(
  [openai-key]="sk-proj-$(rep A 40)"
  [github-token]="gho_$(rep b 36)"
  [github-pat]="github_pat_$(rep C 30)"
  [private-key]="-----BEGIN RSA PRIV""ATE KEY-----"
  [jwt]="eyJ$(rep h 12).eyJ$(rep p 12).$(rep s 12)"
  [github-app-token]="ghs""_6290214_eyJ$(rep h 30).eyJ$(rep p 300).$(rep s 170)"
)
mkdir -p "$W/bin"
for shape in openai-key github-token github-pat private-key jwt github-app-token; do
  printf '## Issue\ntext\n%s\n' "${SHAPES[$shape]}" > "$W/shape-$shape.in"
  bash "$R" scan "$W/shape-$shape.in" >"$W/4b-$shape.log" 2>&1; expect "scan $shape" 3 $?
  grep -q "^scan: $shape shape" "$W/4b-$shape.log" && { echo "PASS scan named $shape"; pass=$((pass+1)); } || { echo "FAIL scan did not name $shape"; fail=$((fail+1)); }
  grep -qF -- "${SHAPES[$shape]}" "$W/4b-$shape.log" && { echo "FAIL scan printed the $shape value"; fail=$((fail+1)); }
  rm -f "$W/codex-called"
  printf '#!/usr/bin/env bash\necho "$*" >> "%s/codex-called"\nexit 0\n' "$W" > "$W/bin/codex"; chmod +x "$W/bin/codex"
  PATH="$W/bin:$PATH" bash "$R" codex "$W/shape-$shape.in" "$W/shape-$shape-out.json" "$W/shape-$shape" >"$W/4c-$shape.log" 2>&1; expect "codex stops on $shape" 3 $?
  [ -e "$W/codex-called" ] && { echo "FAIL codex called for $shape"; fail=$((fail+1)); } || { echo "PASS codex not called for $shape"; pass=$((pass+1)); }
done

# 5. scan: the scanner's own source and SKILL.md hold no match -> 0
bash "$R" scan "$R" >"$W/5.log" 2>&1; expect "scan own source" 0 $?
bash "$R" scan "$REPO/.claude/skills/fix-issue/SKILL.md" >"$W/5b.log" 2>&1; expect "scan SKILL.md" 0 $?
bash "$R" scan "$REPO/.claude/skills/fix-issue/review.test.sh" >"$W/5c.log" 2>&1; expect "scan review.test.sh" 0 $?

# 6. codex: fake secret in the input -> stops with 3 before calling codex (stub records calls)
mkdir -p "$W/bin"; cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
echo "\$*" >> "$W/codex-called"
exit 0
STUB
chmod +x "$W/bin/codex"
PATH="$W/bin:$PATH" bash "$R" codex "$W/secret.in" "$W/secret-out.json" "$W/secret" >"$W/6.log" 2>&1; expect "codex stops on secret" 3 $?
if [ -e "$W/codex-called" ]; then echo "FAIL codex was called"; fail=$((fail+1)); else echo "PASS codex was not called"; pass=$((pass+1)); fi

# 7. codex: stub exits non-zero -> unavailable (6)
cat > "$W/bin/codex" <<'STUB'
#!/usr/bin/env bash
case "$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Not logged in"; exit 1;; *) echo "stub failure" >&2; exit 1;; esac
STUB
printf '## Issue\nclean input\n' > "$W/clean.in"
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/unavail-out.json" "$W/unavail" >"$W/7.log" 2>&1; expect "codex unavailable (stub exit 1)" 6 $?

# 8. codex: stub exits 0 but writes no output -> unavailable (6)
cat > "$W/bin/codex" <<'STUB'
#!/usr/bin/env bash
case "$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";; *) exit 0;; esac
STUB
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/empty-out.json" "$W/empty" >"$W/8.log" 2>&1; expect "codex no output" 6 $?

# 9. codex: stub writes into the working tree -> write guard (4)
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) out=""; while [ \$# -gt 0 ]; do [ "\$1" = "-o" ] && out="\$2"; shift; done
     echo stub >> "$REPO/review-guard-fixture.tmp"; cp "$F/valid-approve.json" "\$out";; esac
STUB
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/write-out.json" "$W/write" >"$W/9.log" 2>&1; expect "codex write guard" 4 $?
rm -f "$REPO/review-guard-fixture.tmp"

# 10. codex: stub writes an inconsistent output -> 5
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) out=""; while [ \$# -gt 0 ]; do [ "\$1" = "-o" ] && out="\$2"; shift; done
     cp "$F/verdict-disagrees.json" "\$out";; esac
STUB
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/bad-out.json" "$W/bad" >"$W/10.log" 2>&1; expect "codex inconsistent output" 5 $?

# 11. guard/compare: identical records -> 0; a changed file -> 4
bash "$R" guard "$W/g1" >/dev/null 2>&1; bash "$R" guard "$W/g2" >/dev/null 2>&1
bash "$R" compare "$W/g1" "$W/g2" >"$W/11.log" 2>&1; expect "compare unchanged" 0 $?
echo x > "$REPO/review-guard-fixture.tmp"; bash "$R" guard "$W/g3" >/dev/null 2>&1; rm -f "$REPO/review-guard-fixture.tmp"
bash "$R" compare "$W/g1" "$W/g3" >"$W/11b.log" 2>&1; expect "compare changed" 4 $?

# 12. paths inside the repository are refused (2)
bash "$R" guard "$REPO/guard-record" >"$W/12.log" 2>&1; expect "refuse record inside repo" 2 $?
[ -e "$REPO/guard-record" ] && { echo "FAIL record written in repo"; fail=$((fail+1)); rm -f "$REPO/guard-record"; }

# 13. scan: kebab-case words ending in "sk-" are not OpenAI keys (code-review finding 1)
printf 'docs/business-processes/BP-007-risk-assessment-and-mitigation/process.md\ntask-management-improvements-xyz-abc\n' > "$W/kebab.in"
bash "$R" scan "$W/kebab.in" >"$W/13.log" 2>&1; expect "scan kebab-case path not a key" 0 $?

# 14. check: a relative output path, run from outside the repository (code-review finding 3)
cp "$F/valid-approve.json" "$W/rel-ok.json"
(cd "$W" && bash "$R" check rel-ok.json) >"$W/14.log" 2>&1; expect "check relative valid output" 0 $?

# 15. codex: a relative output path resolves outside the repository, codex writes there (finding 2)
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) out=""; while [ \$# -gt 0 ]; do [ "\$1" = "-o" ] && out="\$2"; shift; done
     cp "$F/valid-approve.json" "\$out";; esac
STUB
chmod +x "$W/bin/codex"
(cd "$W" && PATH="$W/bin:$PATH" bash "$R" codex clean.in rel-out.json rel) >"$W/15.log" 2>&1; expect "codex relative paths" 0 $?
[ -e "$REPO/rel-out.json" ] && { echo "FAIL codex wrote rel-out.json in the repository"; fail=$((fail+1)); rm -f "$REPO/rel-out.json"; } || { echo "PASS nothing written in the repository"; pass=$((pass+1)); }

# 16. check: the validator itself fails (pnpm unavailable) -> tool failure 7, not the reviewer's 5 (finding 4)
mkdir -p "$W/nopnpm"; printf '#!/usr/bin/env bash\necho "pnpm: registry unreachable" >&2\nexit 1\n' > "$W/nopnpm/pnpm"; chmod +x "$W/nopnpm/pnpm"
PATH="$W/nopnpm:$PATH" bash "$R" check "$F/valid-approve.json" >"$W/16.log" 2>&1; expect "check validator failure" 7 $?
# 17. check: unparsable JSON is the reviewer's invalid output (5)
printf '```json\n{"verdict":"approve"}\n```\n' > "$W/fenced.json"
bash "$R" check "$W/fenced.json" >"$W/17.log" 2>&1; expect "check unparsable output" 5 $?
# 18. check prints the pnpm version (finding 8)
grep -q '^check: pnpm [0-9]' "$W/3.log" && { echo "PASS check printed pnpm version"; pass=$((pass+1)); } || { echo "FAIL check did not print pnpm version"; fail=$((fail+1)); }

# 19-23. codex runs on a copy of the working tree, under a permission profile (issue #192).
# Fixtures in the repository, removed by the EXIT trap: an ignored file (matches .env.*), an
# untracked file, and an untracked symlink to the ignored file. Their content is not secret.
ign="$REPO/.env.review-fixture"; unt="$REPO/review-copy-fixture.tmp"; lnk="$REPO/review-link-fixture.tmp"
marker="ignored-fixture-content-$$-$RANDOM"
for p in "$ign" "$unt" "$lnk"; do [ -e "$p" ] || [ -L "$p" ] && { echo "FAIL fixture path already exists, left untouched: $p"; trap - EXIT; rm -rf "$W"; exit 1; }; done
made_fixtures=1
printf '%s\n' "$marker" > "$ign"; echo untracked > "$unt"; ln -s .env.review-fixture "$lnk"
git -C "$REPO" check-ignore -q "$ign" && ! git -C "$REPO" check-ignore -q "$unt" \
  && { echo "PASS fixtures: one ignored, one not"; pass=$((pass+1)); } || { echo "FAIL fixtures ignore status"; fail=$((fail+1)); }
# The stub records its arguments one per line, keeps a copy of the -C directory (symlinks
# kept as links), and writes a valid output; STUB_EXIT makes it fail after recording.
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) printf '%s\n' "\$@" > "$W/args"; out=""; cd_dir=""
     while [ \$# -gt 0 ]; do case "\$1" in -o) out="\$2";; -C) cd_dir="\$2";; esac; shift; done
     printf '%s\n' "\$cd_dir" > "$W/cdir"; rm -rf "$W/seen"; cp -a "\$cd_dir" "$W/seen"
     [ -n "\${STUB_EXIT:-}" ] && exit "\$STUB_EXIT"
     cp "$F/valid-approve.json" "\$out";; esac
STUB
chmod +x "$W/bin/codex"
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/copy-out.json" "$W/copy" >"$W/19.log" 2>&1; expect "codex on the copy" 0 $?
cdir="$(cat "$W/cdir" 2>/dev/null)"
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }
# 19. the copy: outside the repository and the scratch directory, tracked and new files, no ignored file
ok "copy is outside the repository" '[ -n "$cdir" ] && case "$cdir/" in "$REPO"/*) false;; *) true;; esac'
ok "copy is outside the scratch directory" '[ -n "$cdir" ] && case "$cdir/" in "$W"/*) false;; *) true;; esac'
ok "copy holds a tracked file" '[ -f "$W/seen/AGENTS.md" ]'
ok "copy holds a new untracked file" '[ -f "$W/seen/review-copy-fixture.tmp" ]'
ok "copy holds no ignored file" '[ ! -e "$W/seen/.env.review-fixture" ]'
# 20. the call: a permission profile denying every path of the repository root, no legacy sandbox
ok "no --sandbox" '! grep -qxE -e "--sandbox(=.*)?|-s" "$W/args"'
ok "no -m" '! grep -qxE -e "-m|--model(=.*)?" "$W/args"'
ok "skip git repo check" 'grep -qxF -e "--skip-git-repo-check" "$W/args"'
ok "profile extends :read-only" 'grep -qxF "permissions.fix-issue-review.extends=\":read-only\"" "$W/args"'
ok "profile selected" 'grep -qxF "default_permissions=\"fix-issue-review\"" "$W/args"'
fsarg="$(grep -m1 '^permissions\.fix-issue-review\.filesystem=' "$W/args")"
ok "repository root denied" 'grep -qF "\"$REPO\"=\"deny\"" <<< "$fsarg"'
# every denied path is a worktree root of this repository (or its common git directory),
# reached through some mount
ids="$( { git -C "$REPO" worktree list --porcelain | sed -n 's/^worktree //p'; git -C "$REPO" rev-parse --path-format=absolute --git-common-dir; } \
  | while IFS= read -r d; do stat -L -c %d:%i "$d" 2>/dev/null; done)"; all_same=1
while IFS= read -r p; do grep -qxF -- "$(stat -L -c %d:%i "$p" 2>/dev/null)" <<< "$ids" || all_same=0
done < <(grep -oE '"[^"]+"="deny"' <<< "$fsarg" | sed -E 's/^"(.*)"="deny"$/\1/')
ok "every denied path is a root of this repository" '[ "$all_same" -eq 1 ]'
if [ -e "/mnt/wslg/distro$REPO" ]; then
  ok "WSL second mount of the repository denied" 'grep -qF "\"/mnt/wslg/distro$REPO\"=\"deny\"" <<< "$fsarg"'
fi
# 21. symlinks are copied as links, never followed
ok "symlink copied as a link" '[ -L "$W/seen/review-link-fixture.tmp" ]'
ok "ignored content not in the copy" '! grep -rqF -- "$marker" "$W/seen"'
# 22. the copy is removed, after a normal run and after a failing one
ok "copy removed after the run" '[ -n "$cdir" ] && [ ! -e "$cdir" ]'
rm -f "$W/cdir"
STUB_EXIT=1 PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/copyfail-out.json" "$W/copyfail" >"$W/22.log" 2>&1; expect "codex failing on the copy" 6 $?
cdir="$(cat "$W/cdir" 2>/dev/null)"
ok "copy removed after a failing run" '[ -n "$cdir" ] && [ ! -e "$cdir" ]'
# 23. an untracked .codex/ would be copied and could restore the legacy sandbox: refused (2)
if [ -e "$REPO/.codex" ]; then
  echo "SKIP .codex/ refusal: $REPO/.codex already exists and is not this test's to remove"
else
  made_codex_dir=1; mkdir "$REPO/.codex"; echo 'sandbox_mode = "read-only"' > "$REPO/.codex/config.toml"; rm -f "$W/args"
  copies_before="$(ls -d "${TMPDIR:-/tmp}"/fix-issue-review.* 2>/dev/null | sort)"
  PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/codexdir-out.json" "$W/codexdir" >"$W/23.log" 2>&1; expect "codex refuses a .codex/ entry" 2 $?
  ok "codex not called with a .codex/ entry" '[ ! -e "$W/args" ]'
  ok "no copy left after a refused run" '[ "$(ls -d "${TMPDIR:-/tmp}"/fix-issue-review.* 2>/dev/null | sort)" = "$copies_before" ]'
  rm -rf "$REPO/.codex"; made_codex_dir=0
fi
rm -f "$ign" "$unt" "$lnk"; made_fixtures=0

# 24. run from a linked worktree, the main checkout is denied too (code-review finding 2):
# a temporary worktree of HEAD, holding the working tree's review.sh, removed afterwards.
wt="$W/wt"
if git -C "$REPO" worktree add -q --detach "$wt" HEAD >/dev/null 2>&1; then
  made_worktree=1
  cp "$R" "$wt/.claude/skills/fix-issue/review.sh"; rm -f "$W/args"
  cp "$REPO/.claude-context/context/ai-os/review-output.schema.json" "$wt/.claude-context/context/ai-os/review-output.schema.json"
  PATH="$W/bin:$PATH" bash "$wt/.claude/skills/fix-issue/review.sh" codex "$W/clean.in" "$W/wt-out.json" "$W/wtp" >"$W/24.log" 2>&1; expect "codex from a linked worktree" 0 $?
  wfs="$(grep -m1 '^permissions\.fix-issue-review\.filesystem=' "$W/args" 2>/dev/null)"
  ok "linked worktree denied" 'grep -qF "\"$wt\"=\"deny\"" <<< "$wfs"'
  ok "main checkout denied from a linked worktree" 'grep -qF "\"$REPO\"=\"deny\"" <<< "$wfs"'
  git -C "$REPO" worktree remove --force "$wt"; made_worktree=0
else
  echo "FAIL could not create a temporary worktree"; fail=$((fail+1))
fi

# 25-27. a git call that fails while the deny list is collected stops the run (2) before
# codex starts, instead of shortening the list (PR #193 fail-open). A fake git fails, or
# answers nothing, on one call only, and passes every other call to the real git, so that
# review.sh still finds its repository. A codex stub records every call.
realgit="$(command -v git)"; mkdir -p "$W/gitfail"
cat > "$W/gitfail/git" <<STUB
#!/usr/bin/env bash
for a in "\$@"; do
  case "\$a" in "\$GIT_FAIL_ON")
    [ "\${GIT_FAIL_MODE:-}" = empty ] && exit 0
    echo "fake git: failing on \$a" >&2; exit 128;; esac
done
exec "$realgit" "\$@"
STUB
cat > "$W/gitfail/codex" <<STUB
#!/usr/bin/env bash
echo "\$*" >> "$W/gitfail-codex-called"
exit 0
STUB
chmod +x "$W/gitfail/git" "$W/gitfail/codex"
gitfail() { # name fail-on mode
  local gf="$1"   # ok evaluates its check in its own frame: $1 there is the test name
  rm -f "$W/gitfail-codex-called"
  GIT_FAIL_ON="$2" GIT_FAIL_MODE="$3" PATH="$W/gitfail:$PATH" bash "$R" codex "$W/clean.in" "$W/$gf-out.json" "$W/$gf" >"$W/$gf.log" 2>&1
  expect "codex stops when git $2 ${3:-fails}" 2 $?
  ok "git $2 ${3:-fails}: stopped at the deny list" 'grep -qF "could not list the paths to deny" "$W/$gf.log"'
  ok "git $2 ${3:-fails}: codex not called" '[ ! -e "$W/gitfail-codex-called" ]'
}
# 25. `git worktree list` fails: the linked worktrees would drop out of the deny list
gitfail gitfail-worktree worktree ""
# 26. `git rev-parse --git-common-dir` fails: the common git directory would become "" then "/"
gitfail gitfail-commondir --git-common-dir ""
# 27. `git rev-parse --git-common-dir` exits 0 with no output: an empty common dir is refused
gitfail gitfail-commondir-empty --git-common-dir empty

# 28. codex: a call longer than minutes_per_codex_review is stopped -> 8 (issue #370)
cat > "$W/bin/codex" <<'STUB'
#!/usr/bin/env bash
case "$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";; *) sleep 30;; esac
STUB
chmod +x "$W/bin/codex"
printf '{"run_bounds": {"minutes_per_codex_review": 0.05}}\n' > "$W/bounds-short.json"
t0=$(date +%s)
AGENT_PROFILE="$W/bounds-short.json" PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/slow-out.json" "$W/slow" >"$W/28.log" 2>&1; expect "codex review bound" 8 $?
ok "review bound: stopped well before the stub's 30 s" '[ $(( $(date +%s) - t0 )) -lt 25 ]'
ok "review bound: reported with its limit" 'grep -qF "TIMED OUT, bound minutes_per_codex_review reached: limit 0.05 min" "$W/28.log"'
ok "review bound: the call is logged for the run record" 'grep -qE "\"exit\":(124|137)" "$RUN_LOG_DIR/codex-calls.jsonl"'
# 29. codex: unreadable bounds -> refused (2) before codex runs
rm -f "$W/codex-called"
AGENT_PROFILE="$W/no-such-bounds.json" PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/nobounds-out.json" "$W/nobounds" >"$W/29.log" 2>&1; expect "codex without readable bounds" 2 $?

# 30-34. an input holding a path of the repository is refused (9) before anything reaches
# codex, not even `codex login status` (issue #381); the same input with the root replaced
# by `.` passes. The stub records every call, so that a call shows.
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
echo "\$*" >> "$W/codex-called"
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) out=""; while [ \$# -gt 0 ]; do [ "\$1" = "-o" ] && out="\$2"; shift; done
     cp "$F/valid-approve.json" "\$out";; esac
STUB
chmod +x "$W/bin/codex"
# 30. the repository root, in a line of test output (line 3)
printf '## Issue\ntext\nPASS %s/apps/api/tests/A.cs:12\n' "$REPO" > "$W/root.in"
bash "$R" scan "$W/root.in" >"$W/30.log" 2>&1; expect "scan repository root" 9 $?
ok "scan names the line holding the root" 'grep -q "^scan: repository path at line(s) 3 of " "$W/30.log"'
rm -f "$W/codex-called"
PATH="$W/bin:$PATH" bash "$R" codex "$W/root.in" "$W/root-out.json" "$W/root" >"$W/30b.log" 2>&1; expect "codex stops on the repository root" 9 $?
ok "codex not called, not even its login status" '[ ! -e "$W/codex-called" ]'
# 31. every path the review denies (the root and its other mount points, from the call of
# test 20) is refused in an input; on WSL this includes /mnt/wslg/distro<root>
n=0
while IFS= read -r p; do
  n=$((n+1)); printf 'line one\nsee %s/x\n' "$p" > "$W/mount-$n.in"
  bash "$R" scan "$W/mount-$n.in" >"$W/31-$n.log" 2>&1; expect "scan denied path $p" 9 $?
done < <(grep -oE '"[^"]+"="deny"' <<< "$fsarg" | sed -E 's/^"(.*)"="deny"$/\1/')
ok "at least one denied path was tried" '[ "$n" -ge 1 ]'
# 32. the same input with the root replaced by `.` passes, and so does a path that only
# starts with the root's name (a sibling clone such as <root>-dv2)
r="$(cat "$W/root.in")"; printf '%s\n' "${r//"$REPO"/.}" > "$W/relative.in"
bash "$R" scan "$W/relative.in" >"$W/32.log" 2>&1; expect "scan root replaced by ." 0 $?
rm -f "$W/codex-called"
PATH="$W/bin:$PATH" bash "$R" codex "$W/relative.in" "$W/relative-out.json" "$W/relative" >"$W/32b.log" 2>&1; expect "codex on the relative input" 0 $?
printf 'see %s-dv2/apps and %s.bak\n' "$REPO" "$REPO" > "$W/sibling.in"
bash "$R" scan "$W/sibling.in" >"$W/32c.log" 2>&1; expect "scan sibling of the root" 0 $?
# 33. a secret-shaped value and the root in one input: the secret's code (3) wins
printf '%s\nin %s\n' "${SHAPES[github-token]}" "$REPO" > "$W/both.in"
bash "$R" scan "$W/both.in" >"$W/33.log" 2>&1; expect "scan secret and root" 3 $?
# 34. from a linked worktree, the main checkout's path and the worktree's own are refused
wt="$W/wt"   # the path the EXIT trap removes; test 24 removed its own worktree
if git -C "$REPO" worktree add -q --detach "$wt" HEAD >/dev/null 2>&1; then
  made_worktree=1
  cp "$R" "$wt/.claude/skills/fix-issue/review.sh"
  printf 'at %s/apps\n' "$REPO" > "$W/main-from-wt.in"; printf 'at %s/apps\n' "$wt" > "$W/wt-own.in"
  bash "$wt/.claude/skills/fix-issue/review.sh" scan "$W/main-from-wt.in" >"$W/34.log" 2>&1; expect "scan main checkout from a linked worktree" 9 $?
  bash "$wt/.claude/skills/fix-issue/review.sh" scan "$W/wt-own.in" >"$W/34b.log" 2>&1; expect "scan linked worktree's own root" 9 $?
  git -C "$REPO" worktree remove --force "$wt"; made_worktree=0
else
  echo "FAIL could not create a temporary worktree"; fail=$((fail+1))
fi

# 35-58. the agreement rule of ADR-ORG-010 (issue #396): the output's priorities,
# dispositions and resolutions (check), and the decision of a cycle (decide).
# rv <file> <verdict> <blocking> <obligations> <resolutions>: each list a JSON array of
# short forms, expanded here: a blocking finding [priority, regression, title], an
# obligation [priority, title], a resolution [id, status].
rv() {
  jq -n --arg v "$2" --argjson b "$3" --argjson o "$4" --argjson r "$5" '{
    verdict: $v, summary: "Fixture.",
    blocking_findings: [$b[] | {title: .[2], detail: "d", location: "Plan, step 1",
      basis: {kind: "requirement", reference: "Issue Done when, item 1"}, priority: .[0],
      trigger: "t", consequence: "c", regression: .[1], recommendation: "x", escalation: null}],
    verification_obligations: [$o[] | {title: .[1], detail: "d", location: "Plan, step 2",
      basis: {kind: "decision", reference: "ADR-ARCH-055, decision 5"}, priority: .[0],
      criterion: "A test shows it."}],
    resolutions: [$r[] | {finding_id: .[0], status: .[1], evidence: "e"}],
    non_blocking_findings: [], read_markers: []}' > "$F/$1"
}
# 35. check: an output of the earlier shape (no obligations, no resolutions) -> 5
cat > "$F/earlier-shape.json" <<'EOF'
{ "verdict": "approve", "summary": "Fixture: the shape before ADR-ORG-010.", "blocking_findings": [], "non_blocking_findings": [] }
EOF
bash "$R" check "$F/earlier-shape.json" >"$W/35.log" 2>&1; expect "check earlier output shape" 5 $?
# 36. check: a blocking finding without a priority -> 5
jq 'del(.blocking_findings[0].priority)' "$F/verdict-disagrees.json" | jq '.verdict = "block"' > "$F/no-priority.json"
bash "$R" check "$F/no-priority.json" >"$W/36.log" 2>&1; expect "check blocking finding without priority" 5 $?
# 37. check: a P0 left as an obligation, not blocking -> 5
rv p0-obligation.json approve '[]' '[["P0","Tenant isolation left to a test"]]' '[]'
bash "$R" check "$F/p0-obligation.json" >"$W/37.log" 2>&1; expect "check P0 as an obligation" 5 $?
ok "check names the P0 obligation" 'grep -q "P0" "$W/37.log"'
# 38. check: a P1 obligation, verdict approve -> 0
rv p1-obligation.json approve '[]' '[["P1","Day boundary at midnight UTC"]]' '[]'
bash "$R" check "$F/p1-obligation.json" >"$W/38.log" 2>&1; expect "check P1 obligation" 0 $?
# 39-42. check with the earlier identifiers a cycle-2 output must resolve, one per line
printf 'C1\tFirst finding\nC2\tSecond finding\n' > "$W/ids-c"
rv resolves-one.json approve '[]' '[]' '[["C1","resolved"]]'
bash "$R" check "$F/resolves-one.json" "$W/ids-c" >"$W/39.log" 2>&1; expect "check omits an earlier identifier" 5 $?
ok "check names the omitted identifier" 'grep -q "C2" "$W/39.log"'
rv resolves-extra.json approve '[]' '[]' '[["C1","resolved"],["C2","resolved"],["C3","resolved"]]'
bash "$R" check "$F/resolves-extra.json" "$W/ids-c" >"$W/40.log" 2>&1; expect "check resolves an unknown identifier" 5 $?
rv resolves-all.json approve '[]' '[]' '[["C1","resolved"],["C2","resolved"]]'
bash "$R" check "$F/resolves-all.json" "$W/ids-c" >"$W/41.log" 2>&1; expect "check resolves every earlier identifier" 0 $?
bash "$R" check "$F/resolves-all.json" >"$W/42.log" 2>&1; expect "check resolutions without earlier identifiers" 5 $?
# 43. check: an unresolved earlier finding with verdict approve -> inconsistent (5)
rv unresolved-approve.json approve '[]' '[]' '[["C1","resolved"],["C2","unresolved"]]'
bash "$R" check "$F/unresolved-approve.json" "$W/ids-c" >"$W/43.log" 2>&1; expect "check unresolved with approve" 5 $?
rv unresolved-block.json block '[]' '[]' '[["C1","resolved"],["C2","unresolved"]]'
bash "$R" check "$F/unresolved-block.json" "$W/ids-c" >"$W/43b.log" 2>&1; expect "check unresolved with block" 0 $?

# 44-56. decide <plan|diff|breakdown> <cycle> <claude.json|invalid> <codex.json|invalid>
dec() { # name expected-decision args...
  local name="$1" want="$2"; shift 2
  bash "$R" decide "$@" >"$W/dec-$name.log" 2>&1; local rc=$?
  local got; got="$(sed -n 's/^decide: //p' "$W/dec-$name.log" | head -1)"
  if [ "$rc" -eq 0 ] && [ "$got" = "$want" ]; then echo "PASS decide $name ($got)"; pass=$((pass+1))
  else echo "FAIL decide $name (expected $want, got '${got}', exit $rc)"; sed 's/^/  /' "$W/dec-$name.log"; fail=$((fail+1)); fi
}
rv approve.json approve '[]' '[]' '[]'
rv c-block-p1.json block '[["P1",false,"Done when item 2 has no step"]]' '[]' '[]'
# 44. historical, #363 7493481325 F4: in step 2 cycle 2, a new implementation-level P1 (which
# block of curl's header dump gives the status) becomes an obligation; earlier findings resolved
rv h363-claude.json approve '[]' '[]' '[]'
rv h363-codex.json approve '[]' '[["P1","Which header block of curl gives the status"]]' '[["X1","resolved"],["X2","resolved"]]'
dec hist-363-F4 continue plan 2 "$F/h363-claude.json" "$F/h363-codex.json"
ok "decide reports the obligation it carries" 'grep -q "obligations: 1" "$W/dec-hist-363-F4.log"'
# 45. historical, #270 7486790597: cycle-1 findings F1 and F2 resolved; the new F3 and F4 at
# midnight UTC can be met without changing the approach: obligations, the plan continues
rv h270-codex.json approve '[]' '[["P1","The unit of work marks the new day after a rolled-back refusal"],["P1","Retry-After beyond the time left until midnight"]]' '[["X1","resolved"],["X2","resolved"]]'
dec hist-270 continue plan 2 "$F/approve.json" "$F/h270-codex.json"
ok "decide reports both obligations" 'grep -q "obligations: 2" "$W/dec-hist-270.log"'
# 46. every earlier finding resolved, nothing new -> continue
rv resolved.json approve '[]' '[]' '[["C1","resolved"]]'
dec all-resolved continue plan 2 "$F/resolved.json" "$F/approve.json"
# 47. a new P0 in cycle 2 on an unchanged part (not a regression) -> stop, at either step
rv p0-late.json block '[["P0",false,"A tenant reads another tenant'"'"'s counters"]]' '[]' '[]'
dec p0-late-plan stop plan 2 "$F/approve.json" "$F/p0-late.json"
dec p0-late-diff stop diff 2 "$F/approve.json" "$F/p0-late.json"
# 48. a new P1 in step 2 cycle 2, not a regression, even one given as blocking: since
# ADR-ORG-012 (issue #432) it is carried to step 7 as an obligation, and the plan continues
rv p1-design.json block '[["P1",false,"In-memory counters cannot hold a global ceiling across instances"]]' '[]' '[]'
dec p1-design-late continue plan 2 "$F/approve.json" "$F/p1-design.json"
ok "decide names the P1 it carries" 'grep -qF "carried: codex: P1 In-memory counters" "$W/dec-p1-design-late.log"'
# 49. step 7 with an obligation of step 2 left without evidence: never continue
printf 'O1\tDay boundary at midnight UTC\n' > "$W/ids-o"
rv o1-open.json block '[]' '[]' '[["O1","unresolved"]]'
rv o1-done.json approve '[]' '[]' '[["O1","resolved"]]'
dec obligation-open-c1 revise diff 1 "$F/o1-done.json" "$F/o1-open.json"
# since ADR-ORG-011 (issue #423): left open in cycle 2, it goes to the maintainer's
# arbitration in a draft; without the identifiers' priorities, decide cannot tell: stop
printf 'O1\tP1\tDay boundary at midnight UTC\n' > "$W/ids-o-p"; : > "$W/ids-none"
dec obligation-open-c2 draft diff 2 "$F/o1-open.json" "$F/o1-done.json" "$W/ids-o-p" "$W/ids-none"
dec obligation-open-c2-no-ids stop diff 2 "$F/o1-open.json" "$F/o1-done.json"
# 50. a new P1 in step 7 cycle 2, not a regression -> a draft pull request for arbitration
rv p1-diff-late.json block '[["P1",false,"Port 65536 accepted by the URL pattern"]]' '[]' '[]'
dec p1-diff-late draft diff 2 "$F/p1-diff-late.json" "$F/approve.json"
ok "decide lists the open P1 for the draft" 'grep -qF "Port 65536 accepted by the URL pattern" "$W/dec-p1-diff-late.log"'
# 51. a regression introduced by the revision, in cycle 2 -> stop
rv p1-regression.json block '[["P1",true,"The revision drops the retry header"]]' '[]' '[]'
dec p1-regression stop diff 2 "$F/approve.json" "$F/p1-regression.json"
# 52. cycle 1: a blocking finding -> revise; nothing blocking -> continue
dec c1-block revise plan 1 "$F/c-block-p1.json" "$F/approve.json"
dec c1-clean continue plan 1 "$F/approve.json" "$F/p1-obligation.json"
# 53. an invalid output counts as a blocking finding: revise in cycle 1, stop in cycle 2
dec invalid-c1 revise plan 1 invalid "$F/approve.json"
dec invalid-c2 stop diff 2 "$F/approve.json" invalid
# 54. the issue breakdown has no draft: a P1 left in cycle 2 stops for the maintainer
dec breakdown-p1 stop breakdown 2 "$F/approve.json" "$F/p1-diff-late.json"
# 55. obligations belong to step 2: at step 7 one counts as a blocking P1
dec diff-obligation-c1 revise diff 1 "$F/p1-obligation.json" "$F/approve.json"
dec diff-obligation-c2 draft diff 2 "$F/p1-obligation.json" "$F/approve.json"
# 56. usage: an unknown step or cycle -> 2
bash "$R" decide review 1 "$F/approve.json" "$F/approve.json" >"$W/56.log" 2>&1; expect "decide unknown step" 2 $?
bash "$R" decide plan 3 "$F/approve.json" "$F/approve.json" >"$W/56b.log" 2>&1; expect "decide third cycle" 2 $?

# 57. ids and obligations: the identifiers a cycle-2 input gives each reviewer
bash "$R" ids C "$F/c-block-p1.json" >"$W/57.log" 2>&1; expect "ids of blocking findings" 0 $?
ok "ids numbered from the prefix, with each priority" '[ "$(cat "$W/57.log")" = "$(printf "C1\tP1\tDone when item 2 has no step")" ]'
bash "$R" ids X invalid >"$W/57b.log" 2>&1; expect "ids of an invalid output" 0 $?
ok "no identifier for an invalid output" '[ ! -s "$W/57b.log" ]'
bash "$R" obligations "$F/h363-codex.json" "$F/h270-codex.json" >"$W/57c.json" 2>"$W/57c.err"; expect "obligations of step 2" 0 $?
ok "obligations numbered across outputs" '[ "$(jq -r "map(.id) | join(\",\")" "$W/57c.json")" = "O1,O2,O3" ]'
ok "obligations keep their criterion" '[ "$(jq -r ".[0].criterion" "$W/57c.json")" = "A test shows it." ]'
# 58. codex passes the earlier identifiers to check
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) out=""; while [ \$# -gt 0 ]; do [ "\$1" = "-o" ] && out="\$2"; shift; done
     cp "$F/resolves-all.json" "\$out";; esac
STUB
chmod +x "$W/bin/codex"
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/c2-out.json" "$W/c2" "$W/ids-c" >"$W/58.log" 2>&1; expect "codex cycle 2 with identifiers" 0 $?
PATH="$W/bin:$PATH" bash "$R" codex "$W/clean.in" "$W/c2b-out.json" "$W/c2b" >"$W/58b.log" 2>&1; expect "codex cycle 2 without identifiers" 5 $?

# 59-64. noids: a plan given to the reviewers names no finding identifier, so that no reviewer
# is led to answer one it was not given (issue #422; runs of #275 and #272 stopped on it).
# 59-61. one identifier of each prefix, as a whole word, is refused (10) and named
printf 'Plan\n1. Add the test the first review asked for (C1).\n' > "$W/plan-c.md"
bash "$R" noids "$W/plan-c.md" >"$W/59.log" 2>&1; expect "noids refuses C1" 10 $?
ok "noids names C1 and its line" 'grep -qF "finding identifier(s) C1 at line(s) 2 of $W/plan-c.md" "$W/59.log"'
printf 'Plan\n2. Handle the port bound, as `X2` asked.\n' > "$W/plan-x.md"
bash "$R" noids "$W/plan-x.md" >"$W/60.log" 2>&1; expect "noids refuses X2" 10 $?
ok "noids names X2" 'grep -qF "finding identifier(s) X2 at line(s) 2 of" "$W/60.log"'
printf 'Plan\n3. Cover the midnight boundary.\nO3: a test at 23:59:59.\n' > "$W/plan-o.md"
bash "$R" noids "$W/plan-o.md" >"$W/61.log" 2>&1; expect "noids refuses O3" 10 $?
ok "noids names O3 and its line" 'grep -qF "finding identifier(s) O3 at line(s) 3 of" "$W/61.log"'
# 62. a plan with none passes, near misses included: BP and ADR identifiers, a prefix inside a
# word, a digit run followed by a letter, lower case
printf 'Plan\nCover BPXXX-AC-01 and INV-ACCESS-01 (ADR-ORG-010, ADR-ARCH-055).\nKeep SC1, C1x, X2_y, o3 and c1 as they are.\n' > "$W/plan-clean.md"
bash "$R" noids "$W/plan-clean.md" >"$W/62.log" 2>&1; expect "noids accepts a plan with none" 0 $?
ok "noids reports the plan clean" 'grep -qF "noids: clean ($W/plan-clean.md)" "$W/62.log"'
# 63. several identifiers, and several files: every one is named, once, with its lines
printf 'Plan\nC1, O3 and C10.\nX2 again, and C1.\n' > "$W/plan-many.md"
bash "$R" noids "$W/plan-clean.md" "$W/plan-many.md" >"$W/63.log" 2>&1; expect "noids refuses one file of two" 10 $?
ok "noids names every identifier once, with their lines" 'grep -qF "finding identifier(s) C1,C10,O3,X2 at line(s) 2,3 of $W/plan-many.md" "$W/63.log"'
ok "noids reports the clean file clean" 'grep -qF "noids: clean ($W/plan-clean.md)" "$W/63.log"'
# 64. a file that does not exist is a usage error (2), named
bash "$R" noids "$W/no-such-plan.md" >"$W/64.log" 2>&1; expect "noids on a missing file" 2 $?
ok "noids names the missing file" 'grep -qF "no such file: $W/no-such-plan.md" "$W/64.log"'

# 65-70. ADR-ORG-011 (issue #423): at the diff review's second cycle, a P1 left open opens a
# draft; a P0, a regression or an invalid output stops; the plan and the breakdown keep
# ADR-ORG-010. decide reads each earlier identifier's priority from the identifiers files.
printf 'C1\tP1\tDone when item 2 has no step\n' > "$W/ids-c1-p1"
printf 'C1\tP0\tA tenant reads another tenant'"'"'s counters\n' > "$W/ids-c1-p0"
printf 'C1\tP1\tDone when item 2 has no step\nO1\tP1\tDay boundary at midnight UTC\n' > "$W/ids-c1-o1"
rv c1-open.json block '[]' '[]' '[["C1","unresolved"]]'
rv c1-o1-open.json block '[]' '[]' '[["C1","resolved"],["O1","unresolved"]]'
rv c1-open-regression.json block '[["P1",true,"The revision drops the retry header"]]' '[]' '[["C1","unresolved"]]'
# 65. an earlier P1 left unresolved -> draft, naming it
dec diff-c2-earlier-p1 draft diff 2 "$F/c1-open.json" "$F/approve.json" "$W/ids-c1-p1" "$W/ids-none"
ok "decide names the earlier P1 for the draft" 'grep -qF "C1" "$W/dec-diff-c2-earlier-p1.log"'
# 66. an earlier P0 left unresolved -> stop
dec diff-c2-earlier-p0 stop diff 2 "$F/c1-open.json" "$F/approve.json" "$W/ids-c1-p0" "$W/ids-none"
# 67. an unresolved identifier the identifiers file does not list -> stop
dec diff-c2-unlisted stop diff 2 "$F/c1-open.json" "$F/approve.json" "$W/ids-none" "$W/ids-none"
# 68. an obligation left open with an earlier P1 resolved -> draft; with a regression -> stop
dec diff-c2-obligation draft diff 2 "$F/c1-o1-open.json" "$F/approve.json" "$W/ids-c1-o1" "$W/ids-none"
dec diff-c2-open-and-regression stop diff 2 "$F/c1-open-regression.json" "$F/approve.json" "$W/ids-c1-p1" "$W/ids-none"
# 69. the plan and the breakdown keep ADR-ORG-010: an earlier P1 left unresolved stops
dec plan-c2-earlier-p1 stop plan 2 "$F/c1-open.json" "$F/approve.json" "$W/ids-c1-p1" "$W/ids-none"
dec breakdown-c2-earlier-p1 stop breakdown 2 "$F/c1-open.json" "$F/approve.json" "$W/ids-c1-p1" "$W/ids-none"
# 70. usage: one identifiers file without the other, or one that does not exist -> 2
bash "$R" decide diff 2 "$F/approve.json" "$F/approve.json" "$W/ids-none" >"$W/70.log" 2>&1; expect "decide with one identifiers file" 2 $?
bash "$R" decide diff 2 "$F/approve.json" "$F/approve.json" "$W/ids-none" "$W/no-such.ids" >"$W/70b.log" 2>&1; expect "decide with a missing identifiers file" 2 $?

# 71-73. pending: the obligations a reviewer did not resolve at the diff review's first cycle,
# which its second cycle is asked again (ADR-ORG-011); one resolved then is not asked again.
bash "$R" obligations "$F/h363-codex.json" "$F/h270-codex.json" > "$W/obl3.json"
rv o-first.json block '[]' '[]' '[["O1","resolved"],["O2","unresolved"],["O3","unresolved"]]'
# 71. O1 resolved at the first cycle is left out; O2 and O3 stay, with priority and title
bash "$R" pending "$W/obl3.json" "$F/o-first.json" >"$W/71.log" 2>&1; expect "pending after a first cycle" 0 $?
ok "pending leaves out the resolved obligation" '[ "$(cut -f1 "$W/71.log" | paste -sd, -)" = "O2,O3" ]'
ok "pending keeps priority and title" '[ "$(sed -n 1p "$W/71.log")" = "$(printf "O2\tP1\tThe unit of work marks the new day after a rolled-back refusal")" ]'
# 72. an invalid first-cycle output resolved nothing: every obligation stays
bash "$R" pending "$W/obl3.json" invalid >"$W/72.log" 2>&1; expect "pending after an invalid output" 0 $?
ok "pending keeps every obligation" '[ "$(cut -f1 "$W/72.log" | paste -sd, -)" = "O1,O2,O3" ]'
# 73. its output is an identifiers file that check accepts; a missing file is a usage error
rv o-second.json approve '[]' '[]' '[["O2","resolved"],["O3","resolved"]]'
bash "$R" check "$F/o-second.json" "$W/71.log" >"$W/73.log" 2>&1; expect "check against pending identifiers" 0 $?
bash "$R" pending "$W/no-such.json" "$F/o-first.json" >"$W/73b.log" 2>&1; expect "pending without obligations file" 2 $?

# 74-82. ADR-ORG-012 (issue #432): at the plan review's second cycle, a new P1 that is not a
# regression and not escalated is carried to step 7 as an obligation; a P0, a regression, an
# earlier finding left unresolved, an invalid output or an escalated finding stops; an
# escalated finding stops the plan and the diff at either cycle; the breakdown is unchanged.
withbasis() { jq --arg r "$3" '.blocking_findings[0].basis = {kind: "decision", reference: $r}
  | .blocking_findings[0].recommendation = $ARGS.named.c' --arg c "$4" "$F/$1" > "$F/$2"; }
escalate() { jq --arg e "$3" '.blocking_findings[0].escalation = $e' "$F/$1" > "$F/$2"; }
# 74. #318 attempt 1: a new P1 of the second reviewer, cycle 2 of the plan review -> continue
rv h318-a1.json block '[["P1",false,"A completed flow can still verify another contact"]]' '[]' '[]'
dec h318-a1 continue plan 2 "$F/approve.json" "$F/h318-a1.json"
ok "decide carries the P1 of #318 attempt 1" 'grep -qF "carried: codex: P1 A completed flow" "$W/dec-h318-a1.log"'
# 75. #318 attempt 2: an earlier finding left unresolved and a regression -> stop
rv h318-a2.json block '[["P1",true,"The revision drops the contact check"]]' '[]' '[["X1","unresolved"]]'
printf 'X1\tP1\tThe meaning of Done when item 3\n' > "$W/ids-x1-p1"
dec h318-a2 stop plan 2 "$F/approve.json" "$F/h318-a2.json" "$W/ids-none" "$W/ids-x1-p1"
# 76. #318 attempt 3: a new P1 whose basis is a decision (ADR-ARCH-034) -> continue
rv h318-a3-base.json block '[["P1",false,"The pages endpoint is planned in SaasBtp.Identity.Adapters"]]' '[]' '[]'
withbasis h318-a3-base.json h318-a3.json "ADR-ARCH-034, decision 1" "The endpoint lives in the sign-in Features slice, behind a Features port implemented in Adapters."
dec h318-a3 continue plan 2 "$F/approve.json" "$F/h318-a3.json"
# 77. #276: a new P1 whose basis is a decision (ADR-ARCH-057) -> continue
rv h276-base.json block '[["P1",false,"The recording transaction can return 403 before re-reading the session"]]' '[]' '[]'
withbasis h276-base.json h276.json "ADR-ARCH-057, decisions 4 and 5" "The session is re-read before any 403 is returned."
dec h276 continue plan 2 "$F/approve.json" "$F/h276.json"
# 78. a new P0 at the plan review's second cycle still stops (case 47); with a P1 beside it too
rv p0-and-p1.json block '[["P0","false","x"]]' '[]' '[]'
jq '.blocking_findings = [.blocking_findings[0] | .priority = "P0" | .regression = false | .title = "A tenant reads another tenant'"'"'s counters"] + [(.blocking_findings[0] | .priority = "P1" | .regression = false | .title = "A minor P1")]' "$F/p0-and-p1.json" > "$F/p0-and-p1b.json"
dec p0-with-p1-plan stop plan 2 "$F/approve.json" "$F/p0-and-p1b.json"
# 79. an escalated finding stops the plan and the diff at either cycle
escalate h318-a1.json esc-meaning.json requirement_meaning
dec esc-plan-c1 stop plan 1 "$F/esc-meaning.json" "$F/approve.json"
dec esc-plan-c2 stop plan 2 "$F/approve.json" "$F/esc-meaning.json"
dec esc-diff-c1 stop diff 1 "$F/esc-meaning.json" "$F/approve.json"
dec esc-diff-c2 stop diff 2 "$F/approve.json" "$F/esc-meaning.json"
ok "decide names the escalation" 'grep -qF "requirement_meaning" "$W/dec-esc-plan-c1.log"'
escalate h318-a1.json esc-conflict.json decision_conflict
escalate h318-a1.json esc-product.json product_choice
dec esc-conflict stop plan 2 "$F/approve.json" "$F/esc-conflict.json"
dec esc-product stop plan 1 "$F/esc-product.json" "$F/approve.json"
# 80. check accepts the three reasons and refuses any other, or one on an obligation -> 5
bash "$R" check "$F/esc-meaning.json" >"$W/80a.log" 2>&1; expect "check: escalation requirement_meaning" 0 $?
bash "$R" check "$F/esc-product.json" >"$W/80b.log" 2>&1; expect "check: escalation product_choice" 0 $?
escalate h318-a1.json esc-other.json other
bash "$R" check "$F/esc-other.json" >"$W/80c.log" 2>&1; expect "check: escalation outside the list" 5 $?
jq '.verification_obligations[0].escalation = "product_choice"' "$F/p1-obligation.json" > "$F/esc-on-obligation.json"
bash "$R" check "$F/esc-on-obligation.json" >"$W/80d.log" 2>&1; expect "check: escalation on an obligation" 5 $?
# 81. obligations --carry collects the carried P1s, origin plan-c2, criterion from the
# finding's recommendation, numbered after the obligations; left open at step 7 -> draft
bash "$R" obligations "$F/h363-codex.json" --carry "$F/approve.json" "$F/h318-a3.json" >"$W/81.json" 2>"$W/81.err"; expect "obligations with carried P1s" 0 $?
ok "carried P1 numbered after the obligations, with its origin" '[ "$(jq -r "[.[] | .id + \"=\" + (.origin // \"plan\")] | join(\",\")" "$W/81.json")" = "O1=plan,O2=plan-c2" ]'
ok "carried P1 keeps its criterion and basis" '[ "$(jq -r ".[1].criterion" "$W/81.json")" = "The endpoint lives in the sign-in Features slice, behind a Features port implemented in Adapters." ] && [ "$(jq -r ".[1].basis.reference" "$W/81.json")" = "ADR-ARCH-034, decision 1" ]'
bash "$R" pending "$W/81.json" invalid > "$W/ids-carried"
rv carried-open.json block '[]' '[]' '[["O1","resolved"],["O2","unresolved"]]'
dec carried-open-c2 draft diff 2 "$F/carried-open.json" "$F/approve.json" "$W/ids-carried" "$W/ids-none"
# a carried obligation never comes from a P0, a regression or an escalated finding
bash "$R" obligations --carry "$F/p0-late.json" "$F/h318-a2.json" "$F/esc-meaning.json" >"$W/81b.json" 2>&1; expect "obligations: nothing to carry" 0 $?
ok "nothing carried from a P0, a regression or an escalation" '[ "$(jq length "$W/81b.json")" = 0 ]'
# 82. the issue breakdown review is unchanged: a new P1 at its second cycle stops
dec breakdown-c2-new-p1 stop breakdown 2 "$F/approve.json" "$F/h318-a1.json"

# 83-87. the diff review continues when nothing is open (issue #434; ADR-ORG-010 §5,
# ADR-ORG-011, ADR-ORG-012): pinned at both cycles, so that a change of decide that stops or
# drafts an approved diff fails here and not on a real run.
rv o1-resolved.json approve '[]' '[]' '[["O1","resolved"]]'
rv c1-resolved.json approve '[]' '[]' '[["C1","resolved"]]'
# 83. diff review, first cycle: both approve, nothing listed
dec diff-c1-clean continue diff 1 "$F/approve.json" "$F/approve.json"
# 84. diff review, first cycle: both resolve the plan's obligation
dec diff-c1-obligations-resolved continue diff 1 "$F/o1-resolved.json" "$F/o1-resolved.json"
# 85. diff review, second cycle: both approve, without identifiers files
dec diff-c2-clean continue diff 2 "$F/approve.json" "$F/approve.json"
# 86. diff review, second cycle: an earlier P1 resolved by its reviewer, with identifiers files
dec diff-c2-earlier-resolved continue diff 2 "$F/c1-resolved.json" "$F/approve.json" "$W/ids-c1-p1" "$W/ids-none"
# 87. diff review, second cycle: the obligation one reviewer left in the first cycle, resolved
# now; the other resolved it then and is not asked again (ADR-ORG-011)
dec diff-c2-obligation-resolved continue diff 2 "$F/o1-resolved.json" "$F/approve.json" "$W/ids-o-p" "$W/ids-none"

# 88-90. issue #436: escalation is required on a blocking finding, as every property, by the
# second reviewer's strict mode; null unless escalated
jq '.blocking_findings[0] |= del(.escalation)' "$F/h318-a1.json" > "$F/no-escalation-key.json"
bash "$R" check "$F/no-escalation-key.json" >"$W/88.log" 2>&1; expect "check: blocking finding without escalation" 5 $?
bash "$R" check "$F/h318-a1.json" >"$W/89.log" 2>&1; expect "check: blocking finding with escalation null" 0 $?
# 90. obligations --carry still carries a P1 whose escalation is null, and not an escalated one
bash "$R" obligations --carry "$F/h318-a1.json" "$F/esc-meaning.json" >"$W/90.json" 2>&1; expect "obligations --carry with escalation null" 0 $?
ok "the P1 with escalation null is carried, the escalated one is not" '[ "$(jq -r "[.[] | .title] | join(\";\")" "$W/90.json")" = "A completed flow can still verify another contact" ]'

# 91-98. issue #445: idsfile writes a reviewer's identifiers file for a cycle, from the
# obligations file and that reviewer's previous output, so that the agent never writes it
# by hand (#320 on #444: both files left empty at the diff review's first cycle, exit 5)
# 91. plan review, first cycle: nothing to answer, an empty file
bash "$R" idsfile "$W/91.ids" C >"$W/91.log" 2>&1; expect "idsfile: plan, first cycle" 0 $?
ok "idsfile: plan, first cycle, an empty file" '[ -f "$W/91.ids" ] && [ ! -s "$W/91.ids" ]'
# 92. diff review, first cycle: every obligation, as pending prints them
bash "$R" idsfile "$W/92.ids" X --obligations "$W/obl3.json" >"$W/92.log" 2>&1; expect "idsfile: diff, first cycle" 0 $?
ok "idsfile: diff, first cycle, every obligation" 'cmp -s "$W/92.ids" <(bash "$R" pending "$W/obl3.json" invalid)'
# 93. diff review, second cycle: the obligations left open, then the reviewer's own findings
rv o-first-block.json block '[["P1",false,"The retry is not bounded"]]' '[]' '[["O1","resolved"],["O2","unresolved"],["O3","unresolved"]]'
bash "$R" idsfile "$W/93.ids" C --obligations "$W/obl3.json" --previous "$F/o-first-block.json" >"$W/93.log" 2>&1; expect "idsfile: diff, second cycle" 0 $?
ok "idsfile: diff, second cycle, pending obligations then findings" '[ "$(cut -f1 "$W/93.ids" | paste -sd, -)" = "O2,O3,C1" ]'
ok "idsfile: diff, second cycle, the finding's priority and title" '[ "$(sed -n 3p "$W/93.ids")" = "$(printf "C1\tP1\tThe retry is not bounded")" ]'
# 94. plan review, second cycle: the reviewer's own findings only
bash "$R" idsfile "$W/94.ids" X --previous "$F/c-block-p1.json" >"$W/94.log" 2>&1; expect "idsfile: plan, second cycle" 0 $?
ok "idsfile: plan, second cycle, as ids prints them" 'cmp -s "$W/94.ids" <(bash "$R" ids X "$F/c-block-p1.json")'
# 95. after an invalid first-cycle output: every obligation, no finding
bash "$R" idsfile "$W/95.ids" C --obligations "$W/obl3.json" --previous invalid >"$W/95.log" 2>&1; expect "idsfile: after an invalid output" 0 $?
ok "idsfile: after an invalid output, every obligation and nothing else" '[ "$(cut -f1 "$W/95.ids" | paste -sd, -)" = "O1,O2,O3" ]'
# 96. an existing file is never overwritten
printf 'C9\tP1\tkept\n' > "$W/96.ids"
bash "$R" idsfile "$W/96.ids" C --obligations "$W/obl3.json" >"$W/96.log" 2>&1; expect "idsfile: existing file refused" 2 $?
ok "idsfile: existing file left as it was" '[ "$(cat "$W/96.ids")" = "$(printf "C9\tP1\tkept")" ]'
# 97. usage: a bad prefix, a missing obligations or previous file, an unknown option -> 2
bash "$R" idsfile "$W/97a.ids" c >"$W/97a.log" 2>&1; expect "idsfile: bad prefix" 2 $?
bash "$R" idsfile "$W/97b.ids" C --obligations "$W/no-such.json" >"$W/97b.log" 2>&1; expect "idsfile: missing obligations file" 2 $?
bash "$R" idsfile "$W/97c.ids" C --previous "$W/no-such.json" >"$W/97c.log" 2>&1; expect "idsfile: missing previous output" 2 $?
bash "$R" idsfile "$W/97d.ids" C --other x >"$W/97d.log" 2>&1; expect "idsfile: unknown option" 2 $?
bash "$R" idsfile "$REPO/review-ids-fixture.ids" C >"$W/97e.log" 2>&1; expect "idsfile: inside the repository" 2 $?
ok "idsfile: no file left by a refused call" '[ ! -e "$REPO/review-ids-fixture.ids" ]'
ok "idsfile: no file left by a refused call, outside" '[ ! -e "$W/97a.ids" ] && [ ! -e "$W/97b.ids" ] && [ ! -e "$W/97c.ids" ] && [ ! -e "$W/97d.ids" ]'
# 98. the friction itself: a first-cycle output that answers every obligation fails check
# against an empty file, and passes against the file idsfile wrote
rv o-all.json approve '[]' '[]' '[["O1","resolved"],["O2","resolved"],["O3","resolved"]]'
: > "$W/98-empty.ids"
bash "$R" check "$F/o-all.json" "$W/98-empty.ids" >"$W/98a.log" 2>&1; expect "check: answers against an empty file" 5 $?
bash "$R" check "$F/o-all.json" "$W/92.ids" >"$W/98b.log" 2>&1; expect "check: answers against the file idsfile wrote" 0 $?

# 99-107. issue #446: a reviewer reads its input from a file that review.sh marks; each
# reviewer returns the read markers it read, in order, and check compares them (ADR-ORG-013)
seq -f 'input line %g' 450 > "$W/m.in"; cp "$W/m.in" "$W/m.orig"
# 99. mark: one marker after every 200 lines and one at the end, each on its own line
bash "$R" mark "$W/m.in" >"$W/99.log" 2>&1; expect "mark: a 450-line input" 0 $?
ok "mark: three markers for 450 lines" '[ "$(grep -c . "$W/m.in.markers" 2>/dev/null)" = 3 ]'
ok "mark: markers are read-marker-<ten digits>" '[ -s "$W/m.in.markers" ] && ! grep -vqxE "read-marker-[0-9]{10}" "$W/m.in.markers"'
ok "mark: markers are distinct" '[ "$(sort -u "$W/m.in.markers" | grep -c .)" = 3 ]'
ok "mark: markers in the input, in order, after lines 200, 400 and at the end" \
  '[ "$(grep -nxE "read-marker-[0-9]{10}" "$W/m.in" | cut -d: -f1 | paste -sd, -)" = "201,402,453" ] && cmp -s <(grep -xE "read-marker-[0-9]{10}" "$W/m.in") "$W/m.in.markers"'
ok "mark: the input otherwise unchanged" 'cmp -s <(grep -vxE "read-marker-[0-9]{10}" "$W/m.in") "$W/m.orig"'
# 100. a marked input is still sendable: no secret shape, no finding identifier
bash "$R" scan "$W/m.in" >"$W/100a.log" 2>&1; expect "mark: marked input passes scan" 0 $?
bash "$R" noids "$W/m.in" >"$W/100b.log" 2>&1; expect "mark: marked input passes noids" 0 $?
# 101. mark: a short input gets its end marker; two inputs get different markers
printf 'one line\n' > "$W/m1.in"; printf 'one line\n' > "$W/m2.in"
bash "$R" mark "$W/m1.in" >/dev/null 2>&1; bash "$R" mark "$W/m2.in" >/dev/null 2>&1
ok "mark: one marker for a one-line input" '[ "$(grep -c . "$W/m1.in.markers" 2>/dev/null)" = 1 ] && [ "$(tail -1 "$W/m1.in")" = "$(cat "$W/m1.in.markers")" ]'
ok "mark: markers differ between inputs" '[ -s "$W/m1.in.markers" ] && ! cmp -s "$W/m1.in.markers" "$W/m2.in.markers"'
# 102. mark refuses an input already marked, a missing input, an input inside the repository
cp "$W/m.in" "$W/m.again"
bash "$R" mark "$W/m.in" >"$W/102a.log" 2>&1; expect "mark: already marked (markers file)" 2 $?
ok "mark: an already marked input left as it was" 'cmp -s "$W/m.in" "$W/m.again"'
cp "$W/m.in" "$W/m-copy.in"
bash "$R" mark "$W/m-copy.in" >"$W/102b.log" 2>&1; expect "mark: already marked (marker lines)" 2 $?
ok "mark: no markers file for a refused input" '[ ! -e "$W/m-copy.in.markers" ]'
printf 'no marker yet\n' > "$W/m3.in"; printf 'read-marker-1234567890\n' > "$W/m3.in.markers"
bash "$R" mark "$W/m3.in" >"$W/102e.log" 2>&1; expect "mark: a markers file already there" 2 $?
ok "mark: the input and its markers file left as they were" '[ "$(cat "$W/m3.in")" = "no marker yet" ] && [ "$(cat "$W/m3.in.markers")" = "read-marker-1234567890" ]'
bash "$R" mark "$W/no-such.in" >"$W/102c.log" 2>&1; expect "mark: missing input" 2 $?
printf 'x\n' > "$REPO/review-mark-fixture.in"
bash "$R" mark "$REPO/review-mark-fixture.in" >"$W/102d.log" 2>&1; expect "mark: input inside the repository" 2 $?
ok "mark: nothing written in the repository" '[ ! -e "$REPO/review-mark-fixture.in.markers" ] && [ "$(cat "$REPO/review-mark-fixture.in")" = x ]'
rm -f "$REPO/review-mark-fixture.in" "$REPO/review-mark-fixture.in.markers"
# 103. check --markers: the markers read, every one and in order -> 0
mk_out() { jq --slurpfile m <(jq -R . "$2") '. + {read_markers: $m}' "$F/valid-approve.json" > "$1"; }
jq_out() { jq "$2" "$F/valid-approve.json" > "$1"; }
mk_out "$W/m-ok.json" "$W/m.in.markers"
bash "$R" check "$W/m-ok.json" --markers "$W/m.in.markers" >"$W/103.log" 2>&1; expect "check --markers: every marker, in order" 0 $?
ok "check --markers: says how many markers matched" 'grep -qF "read markers: 3 of 3" "$W/103.log"'
# 104. check --markers: a marker missing, two swapped, one extra, none -> 5
m1="$(sed -n 1p "$W/m.in.markers")"; m2="$(sed -n 2p "$W/m.in.markers")"; m3="$(sed -n 3p "$W/m.in.markers")"
jq_out "$W/m-miss.json" ". + {read_markers: [\"$m1\", \"$m3\"]}"
jq_out "$W/m-swap.json" ". + {read_markers: [\"$m2\", \"$m1\", \"$m3\"]}"
jq_out "$W/m-extra.json" ". + {read_markers: [\"$m1\", \"$m2\", \"$m3\", \"read-marker-0000000000\"]}"
jq_out "$W/m-none.json" ". + {read_markers: []}"
jq_out "$W/m-joined.json" ". + {read_markers: [\"$m1\n$m2\", \"$m3\"]}"
for c in miss swap extra none joined; do
  bash "$R" check "$W/m-$c.json" --markers "$W/m.in.markers" >"$W/104-$c.log" 2>&1; expect "check --markers: $c" 5 $?
done
ok "check --markers: says the markers differ" 'grep -qF "INVALID read markers" "$W/104-miss.log"'
# 105. check --markers with identifiers, and usage
jq --slurpfile m <(jq -R . "$W/m.in.markers") '. + {read_markers: $m, resolutions: [{finding_id: "O1", status: "resolved", evidence: "e"}, {finding_id: "O2", status: "resolved", evidence: "e"}, {finding_id: "O3", status: "resolved", evidence: "e"}]}' "$F/valid-approve.json" > "$W/m-ids.json"
bash "$R" check "$W/m-ids.json" "$W/92.ids" --markers "$W/m.in.markers" >"$W/105a.log" 2>&1; expect "check: identifiers and markers" 0 $?
bash "$R" check "$W/m-ok.json" --markers "$W/no-such.markers" >"$W/105b.log" 2>&1; expect "check --markers: missing markers file" 2 $?
bash "$R" check "$W/m-ok.json" --markers >"$W/105c.log" 2>&1; expect "check --markers: no file named" 2 $?
# 106. the schema requires read_markers: an output without them is refused
jq 'del(.read_markers)' "$W/m-ok.json" > "$W/m-absent.json"
bash "$R" check "$W/m-absent.json" >"$W/106.log" 2>&1; expect "check: output without read_markers" 5 $?
# 107. codex: a marked input -> its output's markers are compared
cp "$W/clean.in" "$W/cm.in"; bash "$R" mark "$W/cm.in" >/dev/null 2>&1
mk_out "$W/cm-ok.json" "$W/cm.in.markers"
cat > "$W/bin/codex" <<STUB
#!/usr/bin/env bash
case "\$1" in --version) echo "codex-cli 0.0.0-stub";; login) echo "Logged in using ChatGPT";;
  *) out=""; while [ \$# -gt 0 ]; do [ "\$1" = "-o" ] && out="\$2"; shift; done
     cp "\${STUB_OUT:?}" "\$out";; esac
STUB
chmod +x "$W/bin/codex"
STUB_OUT="$W/cm-ok.json" PATH="$W/bin:$PATH" bash "$R" codex "$W/cm.in" "$W/cm-out1.json" "$W/cm1" >"$W/107a.log" 2>&1; expect "codex: marked input, markers returned" 0 $?
STUB_OUT="$W/m-none.json" PATH="$W/bin:$PATH" bash "$R" codex "$W/cm.in" "$W/cm-out2.json" "$W/cm2" >"$W/107b.log" 2>&1; expect "codex: marked input, no markers returned" 5 $?
ok "codex: the input's markers file was used" 'grep -qF "INVALID read markers" "$W/107b.log"'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
