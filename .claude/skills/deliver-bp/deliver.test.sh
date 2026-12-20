#!/usr/bin/env bash
# Tests for deliver.sh (deliver-bp skill, issue #136). Every fixture is built at runtime in a
# temporary directory outside the repository. No test reaches GitHub: the subcommands that
# call gh run with a stub gh first on PATH, which answers from fixture files and records its
# arguments.
#
#   bash .claude/skills/deliver-bp/deliver.test.sh      # from the repository root
set -u
REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
D="$REPO/.claude/skills/deliver-bp/deliver.sh"
W="$(mktemp -d)"
trap 'rm -rf "$W"' EXIT
pass=0; fail=0
ok()  { echo "PASS $1"; pass=$((pass+1)); }
ko()  { echo "FAIL $1"; fail=$((fail+1)); }
expect() { # name expected_exit actual_exit
  if [ "$2" = "$3" ]; then ok "$1 (exit $3)"; else ko "$1 (expected exit $2, got $3)"; fi
}
has()  { grep -qF -- "$2" "$1"; }                  # file text
line() { [ "$(grep -m1 '^next:' "$1")" = "$2" ]; } # file exact-next-line

# ---------------------------------------------------------------------------------------
# next: the selection rule, on fixture issue graphs. Pure: the gh first on PATH records any
# call and fails, and the test asserts it was never called.
# ---------------------------------------------------------------------------------------
G="$W/graphs"; mkdir -p "$G" "$W/nogh"
printf '#!/usr/bin/env bash\necho "$*" >> "%s/gh-called"\nexit 1\n' "$W" > "$W/nogh/gh"; chmod +x "$W/nogh/gh"
# Each sub-issue: number, state, labels, blocked_by (repository, number, state).
sub() { # number state prio blockers-json
  local labels='["ctx:access","type:story"'
  [ -n "$3" ] && labels="$labels,\"$3\""
  printf '{"number":%s,"state":"%s","labels":%s],"blocked_by":%s}' "$1" "$2" "$labels" "${4:-[]}"
}
blk() { printf '{"repository":"%s","number":%s,"state":"%s"}' "${3:-michaelatsey/saas-btp}" "$1" "$2"; }
graph() { # file sub...
  local f="$1"; shift
  local IFS=,
  printf '{"parent":{"number":300,"state":"open"},"sub_issues":[%s]}\n' "$*" > "$G/$f"
}
nx() { # fixture -> runs next with no gh reachable, output in $W/<fixture>.out
  PATH="$W/nogh:$PATH" bash "$D" next "$G/$1" > "$W/$1.out" 2>&1
}

# An open blocker: 301 (critical) is blocked by an open issue, so 302 (high) is named.
graph open-blocker.json "$(sub 301 open prio:critical "[$(blk 250 open)]")" "$(sub 302 open prio:high)"
nx open-blocker.json; expect "next open blocker" 0 $?
line "$W/open-blocker.json.out" "next: /agent-delivery:fix-issue 302" && ok "open blocker: blocked 301 skipped, 302 named" || ko "open blocker: $(cat "$W/open-blocker.json.out")"

# A closed blocker counts as done: 301 (critical) is named.
graph closed-blocker.json "$(sub 301 open prio:critical "[$(blk 250 closed)]")" "$(sub 302 open prio:high)"
nx closed-blocker.json; expect "next closed blocker" 0 $?
line "$W/closed-blocker.json.out" "next: /agent-delivery:fix-issue 301" && ok "closed blocker: 301 named" || ko "closed blocker: $(cat "$W/closed-blocker.json.out")"

# A blocker in another repository is read by its state like any other.
graph other-repo.json "$(sub 301 open prio:critical "[$(blk 7 open other/repo)]")" "$(sub 305 open prio:low)"
nx other-repo.json; line "$W/other-repo.json.out" "next: /agent-delivery:fix-issue 305" && ok "blocker in another repository is honoured" || ko "other repo: $(cat "$W/other-repo.json.out")"

# Priority beats issue number: 309 (high) before 303 (normal).
graph prio-order.json "$(sub 303 open prio:normal)" "$(sub 309 open prio:high)" "$(sub 304 open prio:low)"
nx prio-order.json; line "$W/prio-order.json.out" "next: /agent-delivery:fix-issue 309" && ok "priority beats issue number" || ko "prio order: $(cat "$W/prio-order.json.out")"

# A priority tie is broken by the lowest issue number, whatever the listing order.
graph prio-tie.json "$(sub 312 open prio:high)" "$(sub 306 open prio:high)" "$(sub 310 open prio:high)"
nx prio-tie.json; expect "next priority tie" 0 $?
line "$W/prio-tie.json.out" "next: /agent-delivery:fix-issue 306" && ok "priority tie: lowest number 306 named" || ko "prio tie: $(cat "$W/prio-tie.json.out")"

# Every rank, from critical to low.
graph ranks.json "$(sub 301 open prio:low)" "$(sub 302 open prio:normal)" "$(sub 303 open prio:high)" "$(sub 304 open prio:critical)"
nx ranks.json; line "$W/ranks.json.out" "next: /agent-delivery:fix-issue 304" && ok "critical ranks first" || ko "ranks: $(cat "$W/ranks.json.out")"

# A closed sub-issue is never named, even unblocked and of a higher priority.
graph closed-sub.json "$(sub 301 closed prio:critical)" "$(sub 302 open prio:low)"
nx closed-sub.json; line "$W/closed-sub.json.out" "next: /agent-delivery:fix-issue 302" && ok "closed sub-issue never named" || ko "closed sub: $(cat "$W/closed-sub.json.out")"

# No open sub-issue is unblocked: none is named, and each open one is listed with its blockers.
graph none-unblocked.json "$(sub 301 open prio:high "[$(blk 250 open)]")" "$(sub 302 open prio:high "[$(blk 301 open),$(blk 251 closed)]")" "$(sub 303 closed prio:high)"
nx none-unblocked.json; expect "next none unblocked" 0 $?
line "$W/none-unblocked.json.out" "next: none, no open sub-issue of #300 is unblocked" && ok "none unblocked: none named" || ko "none unblocked: $(cat "$W/none-unblocked.json.out")"
grep -q '/fix-issue' "$W/none-unblocked.json.out" && ko "none unblocked: an issue was named" || ok "none unblocked: no /fix-issue line"
has "$W/none-unblocked.json.out" "#301 blocked by michaelatsey/saas-btp#250" && has "$W/none-unblocked.json.out" "#302 blocked by michaelatsey/saas-btp#301" \
  && ok "none unblocked: open blockers listed" || ko "none unblocked: blockers not listed: $(cat "$W/none-unblocked.json.out")"
has "$W/none-unblocked.json.out" "#251" && ko "none unblocked: a closed blocker was listed" || ok "none unblocked: closed blocker not listed"

# Every sub-issue closed.
graph all-closed.json "$(sub 301 closed prio:high)" "$(sub 302 closed prio:low)"
nx all-closed.json; expect "next all closed" 0 $?
line "$W/all-closed.json.out" "next: none, every sub-issue of #300 is closed" && ok "all closed reported" || ko "all closed: $(cat "$W/all-closed.json.out")"

# A candidate without exactly one prio:* label stops (8) and is named; nothing is guessed.
graph no-prio.json "$(sub 301 open "")" "$(sub 302 open prio:low)"
nx no-prio.json; expect "next candidate without priority stops" 8 $?
has "$W/no-prio.json.out" "#301" && ok "candidate without priority named in the stop" || ko "no prio: $(cat "$W/no-prio.json.out")"
grep -q '/fix-issue' "$W/no-prio.json.out" && ko "no prio: an issue was named" || ok "no prio: nothing named"
graph two-prio.json "$(sub 301 open 'prio:high","prio:low')"
nx two-prio.json; expect "next candidate with two priorities stops" 8 $?

# A closed or blocked sub-issue without a priority does not prevent naming the candidate.
graph closed-no-prio.json "$(sub 301 closed "")" "$(sub 302 open "" "[$(blk 250 open)]")" "$(sub 303 open prio:normal)"
nx closed-no-prio.json; expect "next ignores labels of non-candidates" 0 $?
line "$W/closed-no-prio.json.out" "next: /agent-delivery:fix-issue 303" && ok "non-candidates without priority ignored" || ko "closed no prio: $(cat "$W/closed-no-prio.json.out")"

# No parent, and a parent with no sub-issue: stop (8), never "every sub-issue is closed".
echo '{"parent":null}' > "$G/no-parent.json"
nx no-parent.json; expect "next no parent stops" 8 $?
has "$W/no-parent.json.out" "no parent issue" && ok "no parent: reason given" || ko "no parent: $(cat "$W/no-parent.json.out")"
echo '{"parent":{"number":300,"state":"open"},"sub_issues":[]}' > "$G/no-subs.json"
nx no-subs.json; expect "next parent without sub-issue stops" 8 $?
has "$W/no-subs.json.out" "every sub-issue" && ko "no subs: reported as all closed" || ok "no subs: not reported as all closed"

# Features (issues-convention.md section 4): a feature is a sub-issue of the parent holding
# sub-issues of its own; each sub-issue carries the number of its feature, or null when it is
# shared work.
fsub() { # number state prio feature blockers-json
  local labels='["ctx:access","type:story"'
  [ -n "$3" ] && labels="$labels,\"$3\""
  printf '{"number":%s,"state":"%s","labels":%s],"feature":%s,"blocked_by":%s}' "$1" "$2" "$labels" "${4:-null}" "${5:-[]}"
}
feat() { # number state prio blockers-json
  printf '{"number":%s,"state":"%s","labels":["ctx:access","type:story","%s"],"blocked_by":%s}' "$1" "$2" "$3" "${4:-[]}"
}
fgraph() { # file features-json sub...
  local f="$1" fs="$2"; shift 2
  local IFS=,
  printf '{"parent":{"number":300,"state":"open"},"features":%s,"sub_issues":[%s]}\n' "$fs" "$*" > "$G/$f"
}
F2="[$(feat 400 open prio:high),$(feat 410 open prio:high)]"

# (a) The started feature's sub-issue is named before a higher-priority sub-issue of another
# feature and a higher-priority shared one.
fgraph f-started.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 402 open prio:normal 400)" \
  "$(fsub 411 open prio:critical 410)" "$(fsub 405 open prio:critical)"
nx f-started.json; expect "next feature in progress" 0 $?
line "$W/f-started.json.out" "next: /agent-delivery:fix-issue 402" && ok "feature in progress: its sub-issue named before another feature's" || ko "f-started: $(cat "$W/f-started.json.out")"

# With no feature started, the first open feature is the one in progress.
fgraph f-first.json "$F2" "$(fsub 402 open prio:low 400)" "$(fsub 411 open prio:normal 410)" "$(fsub 405 open prio:critical)"
nx f-first.json; line "$W/f-first.json.out" "next: /agent-delivery:fix-issue 402" && ok "no feature started: the first open feature's sub-issue named" || ko "f-first: $(cat "$W/f-first.json.out")"

# (b) The feature in progress is blocked by shared work: its shared blocker is named before an
# unrelated shared sub-issue of a higher priority and before another feature's sub-issue.
fgraph f-shared.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 402 open prio:high 400 "[$(blk 405 open)]")" \
  "$(fsub 405 open prio:normal)" "$(fsub 406 open prio:critical)" "$(fsub 411 open prio:critical 410)"
nx f-shared.json; expect "next shared blocker" 0 $?
line "$W/f-shared.json.out" "next: /agent-delivery:fix-issue 405" && ok "(b) the shared blocker of the feature in progress named" || ko "f-shared: $(cat "$W/f-shared.json.out")"

# (b) Two levels deep: 402 waits on 405, which waits on 407; 407 is named.
fgraph f-deep.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 402 open prio:high 400 "[$(blk 405 open)]")" \
  "$(fsub 405 open prio:high "" "[$(blk 407 open)]")" "$(fsub 407 open prio:low)" "$(fsub 406 open prio:critical)" \
  "$(fsub 411 open prio:critical 410)"
nx f-deep.json; line "$W/f-deep.json.out" "next: /agent-delivery:fix-issue 407" && ok "(b) a shared blocker two levels deep named" || ko "f-deep: $(cat "$W/f-deep.json.out")"

# (b) Among several shared blockers, priority then number.
fgraph f-two.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 402 open prio:high 400 "[$(blk 405 open),$(blk 408 open)]")" \
  "$(fsub 405 open prio:normal)" "$(fsub 408 open prio:high)" "$(fsub 406 open prio:critical)"
nx f-two.json; line "$W/f-two.json.out" "next: /agent-delivery:fix-issue 408" && ok "(b) shared blockers ranked by priority" || ko "f-two: $(cat "$W/f-two.json.out")"

# (b) never names another feature's sub-issue: 402 waits on 411 (feature 410); (c) then ranks
# 406 and 411, both critical, and names the lower number, 406.
fgraph f-other.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 402 open prio:high 400 "[$(blk 411 open)]")" \
  "$(fsub 406 open prio:critical)" "$(fsub 411 open prio:critical 410)"
nx f-other.json; line "$W/f-other.json.out" "next: /agent-delivery:fix-issue 406" && ok "(b) never names another feature's sub-issue" || ko "f-other: $(cat "$W/f-other.json.out")"

# (c) Nothing in (a) or (b): the fallback by priority and number, over every candidate.
fgraph f-fallback.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 402 open prio:high 400 "[$(blk 250 open)]")" \
  "$(fsub 406 open prio:low)" "$(fsub 411 open prio:high 410)"
nx f-fallback.json; expect "next fallback" 0 $?
line "$W/f-fallback.json.out" "next: /agent-delivery:fix-issue 411" && ok "(c) fallback by priority and number" || ko "f-fallback: $(cat "$W/f-fallback.json.out")"

# A feature whose sub-issues are all closed waits for the maintainer; the next feature is the
# one in progress, and the waiting one is reported.
fgraph f-done.json "$F2" "$(fsub 401 closed prio:high 400)" "$(fsub 406 open prio:critical)" "$(fsub 411 open prio:normal 410)"
nx f-done.json; line "$W/f-done.json.out" "next: /agent-delivery:fix-issue 411" && ok "a feature with every sub-issue closed is not in progress" || ko "f-done: $(cat "$W/f-done.json.out")"
has "$W/f-done.json.out" "feature #400: every sub-issue is closed" && ok "a feature awaiting the done rule is reported" || ko "f-done note: $(cat "$W/f-done.json.out")"

# A feature blocked by an open feature is not in progress.
fgraph f-blocked.json "[$(feat 400 open prio:high "[$(blk 410 open)]"),$(feat 410 open prio:high)]" \
  "$(fsub 402 open prio:critical 400)" "$(fsub 411 open prio:low 410)"
nx f-blocked.json; line "$W/f-blocked.json.out" "next: /agent-delivery:fix-issue 411" && ok "a feature blocked by an open feature is skipped" || ko "f-blocked: $(cat "$W/f-blocked.json.out")"

# A feature blocked by an open feature keeps its sub-issues out of the fallback too: 400 waits for
# the maintainer (every sub-issue closed), 410 is blocked by it, so the shared 406 is named, not
# 411.
fgraph f-held.json "[$(feat 400 open prio:high),$(feat 410 open prio:high "[$(blk 400 open)]")]" \
  "$(fsub 401 closed prio:high 400)" "$(fsub 411 open prio:critical 410)" "$(fsub 406 open prio:low)"
nx f-held.json; line "$W/f-held.json.out" "next: /agent-delivery:fix-issue 406" && ok "(c) never names a sub-issue of a blocked feature" || ko "f-held: $(cat "$W/f-held.json.out")"

# mode: what a run does, read from the graph.
md() { PATH="$W/nogh:$PATH" bash "$D" mode "$G/$1" 2>&1; }
[ "$(md no-parent.json)" = "mode: derive" ] && ok "mode: derive without a parent" || ko "mode derive: $(md no-parent.json)"
[ "$(md open-blocker.json)" = "mode: extend" ] && ok "mode: extend for an open parent with no feature" || ko "mode extend: $(md open-blocker.json)"
[ "$(md f-started.json)" = "mode: next" ] && ok "mode: next once features exist" || ko "mode next: $(md f-started.json)"
jq '.parent.state = "closed"' "$G/open-blocker.json" > "$G/closed-parent.json"
[ "$(md closed-parent.json)" = "mode: next" ] && ok "mode: next for a closed parent" || ko "mode closed: $(md closed-parent.json)"
PATH="$W/nogh:$PATH" bash "$D" mode "$W/missing.json" > /dev/null 2>&1; expect "mode on a missing graph" 2 $?
[ -e "$W/gh-called" ] && ko "next called gh: $(cat "$W/gh-called")" || ok "next never called gh"

# ---------------------------------------------------------------------------------------
# title and check: fixture BP documents under a fixture root (DELIVER_BP_ROOT).
# ---------------------------------------------------------------------------------------
FR="$W/root"; BPD="$FR/docs/business-processes/BP-777-fixture-process"; mkdir -p "$BPD" "$FR/docs/business-processes/BP-778-acronym"
cat > "$BPD/process.md" <<'EOF'
---
id: BP-777
title: Fixture process
status: validated
---
# BP-777
EOF
cat > "$BPD/acceptance.md" <<'EOF'
---
status: validated
---
**BP777-AC-01 — First**
**BP777-AC-02 — Second**
EOF
cat > "$BPD/contract.md" <<'EOF'
---
status: validated
applies: [INV-FIX-01, ADR-ARCH-018, naming.md#x]
---
## 1. Owner
## 2. Interface
EOF
printf -- '---\ntitle: QHSE audit\n---\n' > "$FR/docs/business-processes/BP-778-acronym/process.md"
# The repository's labels, injected: no GitHub call. type:spike is left out on purpose.
jq -n '[ "ctx:access", "ctx:site", "ctx:safety", "ctx:corrective-actions", "ctx:media", "ctx:notifications",
         "ctx:platform", "type:story", "type:chore", "type:bug", "prio:critical", "prio:high",
         "prio:normal", "prio:low", "offline" ] | map({name: .})' > "$W/labels.json"
DR() { DELIVER_BP_ROOT="$FR" DELIVER_BP_LABELS="$W/labels.json" PATH="$W/nogh:$PATH" bash "$D" "$@"; }

[ "$(DR title BP-777)" = "Implement BP-777 (fixture process)" ] && ok "title lower-cases the first letter" || ko "title: $(DR title BP-777)"
[ "$(DR title BP-778)" = "Implement BP-778 (QHSE audit)" ] && ok "title keeps a leading acronym" || ko "title acronym: $(DR title BP-778)"
DR title BP-779 >/dev/null 2>&1; expect "title of a BP with no folder" 2 $?
DR title BP-7 >/dev/null 2>&1; expect "title of a malformed BP identifier" 2 $?

body() { # file scope-text [offline] [out-of-scope-text]
  {
    printf '## Goal\nG.\n\n## Context\nFrom docs/business-processes/BP-777-fixture-process/.\n\n'
    printf '## Scope\n%s\n\n## Out of scope\n%s\n\n## Done when\nIt holds.\n\n## Proof\nA test.\n' "$2" "${4:-Nothing.}"
    [ -n "${3:-}" ] && printf '\n## Offline behavior\nKept on the device.\n'
    true
  } > "$1"
}
V="$W/valid"; mkdir -p "$V"
body "$V/parent.md" "All the sub-issues." "" "BP777-AC-02, the client part."
body "$V/a.md" "BP777-AC-01, INV-FIX-01, contract.md §1."
body "$V/b.md" "contract.md §2." offline
cat > "$V/manifest.json" <<'EOF'
{
  "bp": "BP-777",
  "parent": {"title": "Implement BP-777 (fixture process)", "labels": ["ctx:access", "type:story", "prio:high"], "body": "parent.md"},
  "sub_issues": [
    {"key": "b", "title": "Keep the request offline", "labels": ["ctx:access", "type:story", "prio:normal", "offline"], "body": "b.md", "blocked_by": ["a", 184], "covers": ["contract.md §2"]},
    {"key": "a", "title": "Create the schema", "labels": ["ctx:access", "type:chore", "prio:high"], "body": "a.md", "blocked_by": [], "covers": ["BP777-AC-01", "INV-FIX-01", "contract.md §1"]}
  ],
  "deferred": [{"id": "BP777-AC-02", "reason": "client part, not in the pilot"}]
}
EOF
DR check "$V" BP-777 > "$W/check-valid.out" 2>&1; expect "check valid breakdown" 0 $?
has "$W/check-valid.out" "creation order: a b" && ok "check: creation order follows blocked_by" || ko "check order: $(cat "$W/check-valid.out")"

# One mutation per rule; each must fail (8) and name its cause.
mut() { # name expected-text jq-filter [file sed-expression]
  local c="$W/m-$1"; rm -rf "$c"; cp -r "$V" "$c"
  jq "$3" "$V/manifest.json" > "$c/manifest.json"
  [ -n "${4:-}" ] && sed -i -e "$5" "$c/$4"
  DR check "$c" BP-777 > "$c.out" 2>&1; local rc=$?
  if [ "$rc" = 8 ] && has "$c.out" "$2"; then ok "check fails on $1"; else ko "check $1 (exit $rc): $(cat "$c.out")"; fi
  grep -qF -- "$REPO" "$c.out" && ko "check $1 printed the repository path" || true
  grep -qF -- "$FR" "$c.out" && ko "check $1 printed the documents root" || true
}
mut missing-heading     'headings are'           '.' a.md '/^## Proof/,$d'
mut heading-order       'headings are'           '.' a.md 's/^## Scope/## Tmp/; s/^## Context/## Scope/; s/^## Tmp/## Context/'
mut extra-heading       'headings are'           '.' a.md '$a ## Notes\nx'
mut empty-section       'empty section(s): Done when' '.' a.md 's/^It holds\.$//'
mut offline-missing     'Offline behavior'       '.' b.md '/^## Offline behavior/,$d'
mut offline-misplaced   'headings are'           '.' b.md '/^## Goal/i ## Offline behavior\nFirst.\n'
mut offline-unlabelled  'headings are'           '(.sub_issues[0].labels) -= ["offline"]'
mut two-ctx             'exactly one ctx:*'      '.sub_issues[1].labels += ["ctx:site"]'
mut no-prio             'exactly one prio:'      '.sub_issues[1].labels -= ["prio:high"]'
mut unknown-label       'unexpected label "bug"' '.sub_issues[1].labels += ["bug"]'
mut no-type             'exactly one type:' '.sub_issues[1].labels -= ["type:chore"]'
mut duplicate-prio      'exactly one prio:' '.sub_issues[1].labels += ["prio:low"]'
mut duplicate-label     'label "ctx:access" given twice' '.sub_issues[1].labels += ["ctx:access"]'
mut parent-no-prio      'parent: exactly one prio:' '.parent.labels -= ["prio:high"]'
c="$W/m-counted"; rm -rf "$c"; cp -r "$V" "$c"; jq '.sub_issues[1].labels -= ["prio:high"] | .parent.labels += ["bug"]' "$V/manifest.json" > "$c/manifest.json"
DR check "$c" BP-777 > "$c.out" 2>&1; expect "check counts every label failure" 8 $?
# Three failures: no prio, and "bug" both outside the convention and absent from the repository.
has "$c.out" "check: 3 item(s) failed" && ok "check: every label failure counted" || ko "check label count: $(cat "$c.out")"
# Labels against the repository's labels (F3, maintainer decision (b)).
mut unknown-ctx         'label "ctx:unknown" does not exist in the repository' '.sub_issues[1].labels = ["ctx:unknown", "type:chore", "prio:high"]'
mut unknown-non-ctx     'label "type:spike" does not exist in the repository'  '.sub_issues[1].labels = ["ctx:access", "type:spike", "prio:high"]'
mut unknown-parent      'parent: label "ctx:unknown" does not exist'           '.parent.labels = ["ctx:unknown", "type:story", "prio:high"]'
# A failed read of the labels makes check fail, never pass: the gh first on PATH fails, so no
# GitHub call is made.
mkdir -p "$W/failgh"; printf '#!/usr/bin/env bash
echo "$*" >> "%s/failgh-called"
echo "HTTP 502" >&2
exit 1
' "$W" > "$W/failgh/gh"; chmod +x "$W/failgh/gh"
DELIVER_BP_ROOT="$FR" PATH="$W/failgh:$PATH" bash "$D" check "$V" BP-777 > "$W/labels-fail.out" 2>&1; expect "check fails when the labels cannot be read" 2 $?
has "$W/labels-fail.out" "could not read the repository's labels" && ! has "$W/labels-fail.out" "check: clean" \
  && ok "check: a failed label read is reported, never clean" || ko "labels fail: $(cat "$W/labels-fail.out")"
grep -qxF -- 'api --paginate repos/michaelatsey/saas-btp/labels?per_page=100' "$W/failgh-called" \
  && ok "check: labels read from repos/michaelatsey/saas-btp/labels, paginated" || ko "labels endpoint: $(cat "$W/failgh-called" 2>/dev/null)"
echo '[]' > "$W/labels-empty.json"
DELIVER_BP_ROOT="$FR" DELIVER_BP_LABELS="$W/labels-empty.json" PATH="$W/nogh:$PATH" bash "$D" check "$V" BP-777 > "$W/labels-empty.out" 2>&1
expect "check fails on an empty label list" 2 $?
printf 'not json' > "$W/labels-bad.json"
DELIVER_BP_ROOT="$FR" DELIVER_BP_LABELS="$W/labels-bad.json" PATH="$W/nogh:$PATH" bash "$D" check "$V" BP-777 > "$W/labels-bad.out" 2>&1
expect "check fails on an unreadable label list" 2 $?
mut no-bp-link          'does not link docs/business-processes/BP-777-fixture-process' '.' a.md 's#docs/business-processes/BP-777-fixture-process/#elsewhere#'
mut unknown-key         'unknown key "zz"'       '.sub_issues[0].blocked_by += ["zz"]'
mut self-blocked        'blocked by itself'      '.sub_issues[1].blocked_by = ["a"]'
mut cycle               'cycle among: b, a'      '.sub_issues[1].blocked_by = ["b"]'
mut uncovered           'BP777-AC-01 is neither covered' '.sub_issues[1].covers -= ["BP777-AC-01"]'
mut invariant-uncovered 'INV-FIX-01 is neither covered' '.sub_issues[1].covers -= ["INV-FIX-01"]'
mut section-uncovered   'contract.md §2 is neither covered' '.sub_issues[0].covers = []'
mut covered-not-named   'covers contract.md §1 but its body does not name it' '.' a.md 's/contract.md §1/contract.md §10/'
mut unknown-cover       'covers unknown identifier "BP777-AC-09"' '.sub_issues[1].covers += ["BP777-AC-09"]'
mut deferred-not-stated "BP777-AC-02 is not stated in the parent's Out of scope" '.' parent.md 's/BP777-AC-02/the second scenario/'
mut deferred-in-scope   "BP777-AC-02 is not stated in the parent's Out of scope" '.' parent.md 's/^All the sub-issues\.$/All, BP777-AC-02 included./; s/^BP777-AC-02, the client part\.$/Nothing./'
mut sub-not-object      'sub_issues[2]: not an object' '.sub_issues += ["x"]'
mut deferred-not-object 'needs an id and a reason' '.deferred = ["BP777-AC-02"]'
mut manifest-not-object 'not a JSON object' '[.]'
DR check "$REPO/.claude" BP-777 > "$W/check-inrepo.out" 2>&1; expect "check refuses a breakdown inside the repository" 2 $?
DR next "$W/missing.json" > "$W/next-missing.out" 2>&1; expect "next on a missing graph" 2 $?
grep -qF -- "$W" "$W/next-missing.out" && ko "next printed an absolute path" || ok "next prints no absolute path"
mut deferred-no-reason  'needs an id and a reason' '.deferred[0].reason = ""'
mut parent-title        'parent: title must be "Implement BP-777 (fixture process)"' '.parent.title = "Implement the fixture"'
mut duplicate-title     'used twice'             '.sub_issues[0].title = "Create the schema"'
mut trailing-period     'title ends with a period' '.sub_issues[1].title = "Create the schema."'
mut wrong-bp            'bp is not BP-777'       '.bp = "BP-001"'
mut body-escape         'inside the breakdown directory' '.sub_issues[1].body = "../a.md"'

# ---------------------------------------------------------------------------------------
# Features and client parts (issues-convention.md section 4): BP-776, whose contract marks client
# parts in its guarantor table.
# ---------------------------------------------------------------------------------------
CBD="$FR/docs/business-processes/BP-776-client-fixture"; mkdir -p "$CBD"
printf -- '---\nid: BP-776\ntitle: Client fixture\nstatus: validated\n---\n# BP-776\n' > "$CBD/process.md"
printf -- '---\nstatus: validated\n---\n**BP776-AC-01 — Sign in**\n**BP776-AC-02 — Edit the profile**\n**BP776-AC-03 — Wrong code**\n' > "$CBD/acceptance.md"
cat > "$CBD/contract.md" <<'EOF'
---
status: validated
applies: [INV-FIX-02, ADR-ARCH-059]
---
## 1. Owner
## 2. Guarantors
| Scenario | Guarantor in production | Proof |
|---|---|---|
| BP776-AC-01 | The sign-in | Host (identity); Client (field) |
| BP776-AC-02 | The profile page | Client (web) |
| BP776-AC-03 | The code check | Host (identity) |
| INV-FIX-02 | The key | Domain |
EOF
bodyc() { # file scope-text [out-of-scope-text]
  printf '## Goal\nG.\n\n## Context\nFrom docs/business-processes/BP-776-client-fixture/.\n\n## Scope\n%s\n\n## Out of scope\n%s\n\n## Done when\nIt holds.\n\n## Proof\nA test.\n' "$2" "${3:-Nothing.}" > "$1"
}
VF="$W/valid-features"; mkdir -p "$VF"
bodyc "$VF/parent.md" "All the sub-issues."
bodyc "$VF/sign-in.md" "BP776-AC-01 and BP776-AC-03, through the field application."
bodyc "$VF/profile.md" "BP776-AC-02, through the web application."
bodyc "$VF/schema.md" "INV-FIX-02, contract.md §1."
bodyc "$VF/sign-in-api.md" "BP776-AC-01, BP776-AC-03, contract.md §2."
bodyc "$VF/sign-in-field.md" "BP776-AC-01 in the field application."
bodyc "$VF/profile-web.md" "BP776-AC-02 in the web application."
cat > "$VF/manifest.json" <<'EOF'
{
  "bp": "BP-776",
  "parent": {"title": "Implement BP-776 (client fixture)", "labels": ["ctx:access", "type:story", "prio:high"], "body": "parent.md"},
  "features": [
    {"key": "sign-in", "title": "Sign in through the field application", "labels": ["ctx:access", "type:story", "prio:high"], "body": "sign-in.md",
     "covers": ["BP776-AC-01", "BP776-AC-03"], "clients": ["field"], "blocked_by": []},
    {"key": "profile", "title": "Edit the profile through the web application", "labels": ["ctx:access", "type:story", "prio:normal"], "body": "profile.md",
     "covers": ["BP776-AC-02"], "clients": ["web"], "blocked_by": ["sign-in"]}
  ],
  "sub_issues": [
    {"key": "schema", "title": "Create the schema", "labels": ["ctx:access", "type:chore", "prio:high"], "body": "schema.md",
     "blocked_by": [], "covers": ["INV-FIX-02", "contract.md §1"]},
    {"key": "sign-in-api", "title": "Sign in on the server", "labels": ["ctx:access", "type:story", "prio:high"], "body": "sign-in-api.md",
     "feature": "sign-in", "part": "server", "blocked_by": ["schema"], "covers": ["BP776-AC-01", "BP776-AC-03", "contract.md §2"]},
    {"key": "sign-in-field", "title": "Sign in from the field application", "labels": ["ctx:access", "type:story", "prio:high"], "body": "sign-in-field.md",
     "feature": "sign-in", "part": "client:field", "blocked_by": ["sign-in-api"], "covers": ["BP776-AC-01"]},
    {"key": "profile-web", "title": "Edit the profile in the web application", "labels": ["ctx:access", "type:story", "prio:normal"], "body": "profile-web.md",
     "feature": "profile", "part": "client:web", "blocked_by": ["sign-in-api"], "covers": ["BP776-AC-02"]}
  ],
  "deferred": []
}
EOF
DR check "$VF" BP-776 > "$W/check-vf.out" 2>&1; expect "check valid breakdown with features" 0 $?
has "$W/check-vf.out" "creation order: schema sign-in-api sign-in-field profile-web" && ok "check: features breakdown clean" || ko "check vf: $(cat "$W/check-vf.out")"

mutf() { # name expected-text jq-filter [file sed-expression]  (on the features breakdown, BP-776)
  local c="$W/mf-$1"; rm -rf "$c"; cp -r "$VF" "$c"
  jq "$3" "$VF/manifest.json" > "$c/manifest.json"
  [ -n "${4:-}" ] && sed -i -e "$5" "$c/$4"
  DR check "$c" BP-776 > "$c.out" 2>&1; local rc=$?
  if [ "$rc" = 8 ] && has "$c.out" "$2"; then ok "check fails on $1"; else ko "check $1 (exit $rc): $(cat "$c.out")"; fi
}
mutf web-part-uncovered   'BP776-AC-02: its Client (web) part is covered by no client:web sub-issue of feature profile' \
                          '(.sub_issues[3].covers) = []'
mutf field-part-uncovered 'BP776-AC-01: its Client (field) part is covered by no client:field sub-issue of feature sign-in' \
                          '(.sub_issues[2].covers) = []'
mutf client-without-sub   'feature sign-in lists client web but has no client:web sub-issue' \
                          '.features[0].clients += ["web"]' sign-in.md 's/field application/field and web applications/'
mutf marker-not-listed    'feature sign-in covers BP776-AC-01, whose proof names Client (field), but does not list client field' \
                          '.features[0].clients = []'
mutf part-not-listed      'sign-in-field: part client:field, but feature sign-in does not list client field' \
                          '.features[0].clients = []'
mutf client-no-feature    'sign-in-field: a client:field sub-issue belongs to no feature' 'del(.sub_issues[2].feature)'
mutf two-features         'BP776-AC-01 is in the covers of 2 features: sign-in, profile' \
                          '.features[1].covers += ["BP776-AC-01"]' profile.md 's/^BP776-AC-02/BP776-AC-01, BP776-AC-02/'
mutf no-feature           "BP776-AC-03 is in no feature's covers" '.features[0].covers -= ["BP776-AC-03"]'
mutf features-required    "BP776-AC-01 is in no feature's covers" 'del(.features) | .sub_issues |= map(del(.feature, .part))'
mutf feature-not-named    'feature sign-in: covers BP776-AC-03 but its body does not name it' '.' sign-in.md 's/ and BP776-AC-03//'
mutf client-not-named     'feature profile: lists client web but its body does not name it' '.' profile.md 's/web application/browser/'
mutf client-substring     'feature profile: lists client web but its body does not name it' '.' profile.md 's/web application/webhook/'
mutf outside-feature      'sign-in-api covers BP776-AC-02, outside the covers of its feature sign-in' \
                          '.sub_issues[1].covers += ["BP776-AC-02"]' sign-in-api.md 's/^BP776-AC-01,/BP776-AC-01, BP776-AC-02,/'
mutf unknown-feature      'sign-in-field: unknown feature "nope"' '.sub_issues[2].feature = "nope"'
mutf feature-no-sub       'feature profile has no sub-issue' '.sub_issues[3].feature = "sign-in" | .sub_issues[3].part = "server"'
mutf feature-not-story    'feature profile: a feature carries type:story' '.features[1].labels = ["ctx:access", "type:chore", "prio:normal"]'
mutf cross-feature        'profile-web is blocked by sign-in-api of feature sign-in, but feature profile is not blocked by feature sign-in' \
                          '.features[1].blocked_by = []'
mutf feature-by-shared    'feature profile is blocked by sub-issue schema, not a feature' '.features[1].blocked_by = ["sign-in", "schema"]'
mutf feature-unknown-key  'feature profile: blocked by unknown key "zz"' '.features[1].blocked_by += ["zz"]'
mutf feature-cycle        'features: cycle among' '.features[0].blocked_by = ["profile"]'
mutf key-reused           'key "sign-in" used twice' '.sub_issues[0].key = "sign-in" | .sub_issues[1].blocked_by = ["sign-in"]'
mutf bad-part             'part must be server, client:field or client:web' '.sub_issues[2].part = "client:tv"'
mutf bad-deferred-part    'needs an id and a reason' '.deferred = [{"id": "BP776-AC-02", "part": "client:tv", "reason": "x"}]'
# A deferred client part: the field part of BP776-AC-01 deferred, stated in the parent's Out of
# scope, its client sub-issue and client gone: clean.
c="$W/mf-deferred-part"; rm -rf "$c"; cp -r "$VF" "$c"; bodyc "$c/parent.md" "All the sub-issues." "The field part of BP776-AC-01."
jq '.deferred = [{"id": "BP776-AC-01", "part": "client:field", "reason": "no field build yet"}] | .features[0].clients = [] | del(.sub_issues[2])' "$VF/manifest.json" > "$c/manifest.json"
DR check "$c" BP-776 > "$c.out" 2>&1; expect "check accepts a deferred client part" 0 $?
# Client (both) needs both applications; an unknown client name fails.
FR2="$W/root2"; cp -r "$FR" "$FR2"; sed -i 's/| Client (web) |/| Client (both) |/' "$FR2/docs/business-processes/BP-776-client-fixture/contract.md"
DELIVER_BP_ROOT="$FR2" DELIVER_BP_LABELS="$W/labels.json" PATH="$W/nogh:$PATH" bash "$D" check "$VF" BP-776 > "$W/check-both.out" 2>&1; rc=$?
[ "$rc" = 8 ] && has "$W/check-both.out" 'feature profile covers BP776-AC-02, whose proof names Client (field), but does not list client field' \
  && ok "check: Client (both) needs both applications" || ko "check both (exit $rc): $(cat "$W/check-both.out")"
sed -i 's/| Client (both) |/| Client (tv) |/' "$FR2/docs/business-processes/BP-776-client-fixture/contract.md"
DELIVER_BP_ROOT="$FR2" DELIVER_BP_LABELS="$W/labels.json" PATH="$W/nogh:$PATH" bash "$D" check "$VF" BP-776 > "$W/check-tv.out" 2>&1; rc=$?
[ "$rc" = 8 ] && has "$W/check-tv.out" 'contract: unknown client "tv" in Client (tv)' && ok "check: an unknown client name fails" || ko "check tv (exit $rc): $(cat "$W/check-tv.out")"

# digest: the breakdown's files, not the files deliver.sh writes there.
d0="$(PATH="$W/nogh:$PATH" bash "$D" digest "$VF")"
[[ "$d0" =~ ^breakdown\ digest:\ [0-9a-f]{64}$ ]] && ok "digest: one line, sha256" || ko "digest: $d0"
echo log > "$VF/check.log"; echo '{}' > "$VF/created.json"
[ "$(PATH="$W/nogh:$PATH" bash "$D" digest "$VF")" = "$d0" ] && ok "digest: unchanged by deliver.sh's own files" || ko "digest changed by check.log"
rm -f "$VF/check.log" "$VF/created.json"
c="$W/digest-copy"; rm -rf "$c"; cp -r "$VF" "$c"; sed -i 's/It holds\./It holds, changed./' "$c/profile.md"
[ "$(PATH="$W/nogh:$PATH" bash "$D" digest "$c")" != "$d0" ] && ok "digest: changes when a body changes" || ko "digest unchanged by a body change"
PATH="$W/nogh:$PATH" bash "$D" digest "$REPO/.claude" > /dev/null 2>&1; expect "digest refuses a directory inside the repository" 2 $?

# ---------------------------------------------------------------------------------------
# graph and create: a fake gh that keeps a small issue store in $GHS. Lists come back one
# item per page, so every list read goes through pagination.
# ---------------------------------------------------------------------------------------
mkdir -p "$W/fakegh"
cat > "$W/fakegh/gh" <<'STUB'
#!/usr/bin/env bash
S="$GHS"; printf '%s\n' "$*" >> "$S/calls"
db() { cat "$S/db.json"; }
case "$1 $2" in
  "issue list")  cat "$S/issues.json" ;;
  "label list")  printf '[{"name":"ctx:access"},{"name":"type:story"},{"name":"type:chore"},{"name":"prio:high"},{"name":"prio:normal"},{"name":"offline"}]\n' ;;
  "repo view")   echo "michaelatsey/saas-btp" ;;
  "issue view")  { [ -e "$S/exists-$3" ] || db | jq -e --argjson n "$3" 'any(.[]; .number == $n)' > /dev/null; } \
                   && echo "{\"number\":$3}" || { echo "Could not resolve to an issue" >&2; exit 1; } ;;
  "issue edit")
    n="$3"; shift 3
    db | jq -e --argjson n "$n" 'any(.[]; .number == $n)' > /dev/null || { echo "no issue #$n" >&2; exit 1; }
    while [ $# -gt 0 ]; do case "$1" in
      --body-file) jq --argjson n "$n" --rawfile b "$2" 'map(if .number == $n then .body = $b else . end)' "$S/db.json" > "$S/db.tmp" && mv "$S/db.tmp" "$S/db.json"; shift ;;
      --add-blocked-by) [ -e "$S/fail-add-blocked" ] && { echo "GraphQL: could not add" >&2; exit 1; }
                        jq --argjson n "$n" --arg b "$2" 'map(if .number == $n then .blocked_by += ($b | split(",") | map(tonumber)) else . end)' "$S/db.json" > "$S/db.tmp" && mv "$S/db.tmp" "$S/db.json"; shift ;;
    esac; shift; done
    echo "https://github.com/michaelatsey/saas-btp/issues/$n" ;;
  "issue create")
    shift 2; title=""; parent=""; blocked=""; labels="[]"; bodyf=/dev/null
    while [ $# -gt 0 ]; do case "$1" in
      --title) title="$2"; shift ;; --parent) parent="$2"; shift ;; --blocked-by) blocked="$2"; shift ;;
      --body-file) bodyf="$2"; shift ;;
      --label) labels="$(jq -c --arg l "$2" '. + [$l]' <<< "$labels")"; shift ;; esac; shift; done
    case "$title" in *FAILME*) echo "GraphQL: something went wrong" >&2; exit 1 ;; esac
    n="$(cat "$S/next")"; echo $((n + 1)) > "$S/next"
    case "$title" in *NOLINK*) blocked="" ;; esac   # created, but its blocker link silently lost
    jq --argjson n "$n" --arg t "$title" --arg p "$parent" --arg b "$blocked" --argjson l "$labels" --rawfile body "$bodyf" \
      '. + [{number: $n, title: $t, state: "open", parent: $p, labels: $l, body: $body,
             blocked_by: ($b | if . == "" then [] else split(",") | map(tonumber) end)}]' "$S/db.json" > "$S/db.tmp" && mv "$S/db.tmp" "$S/db.json"
    echo "https://github.com/michaelatsey/saas-btp/issues/$n"
    case "$title" in *HALFWAY*) echo "failed to add the sub-issue" >&2; exit 1 ;; esac ;;  # created, then gh fails
  "api "*)
    ep="${@: -1}"; ep="${ep%%\?*}"; n="$(sed -E 's#^repos/[^/]+/[^/]+/issues/([0-9]+).*#\1#' <<< "$ep")"
    state() { db | jq -r --argjson n "$1" 'first(.[] | select(.number == $n) | .state) // empty' | grep . || cat "$S/state-$1" 2>/dev/null || echo open; }
    # An issue as the REST API returns it: its id, its repository, its sub-issue count.
    noid="$(cat "$S/no-id" 2>/dev/null || echo '[]')"   # numbers whose id GitHub does not give
    [ -e "$S/no-summary" ] && nosum=true || nosum=false  # GitHub reports no sub_issues_summary
    view='. as $all | def one: {id: (.number as $x | if ($noid | index($x)) then null else $x + 90000 end), number, title, state, body: (.body // null),
            repository_url: "https://api.github.com/repos/\(.repository // "michaelatsey/saas-btp")",
            labels: (.labels | map({name: .})),
            sub_issues_summary: (if $nosum then null else {total: (.number as $x | [$all[] | select(.parent == ($x | tostring))] | length)} end)};'
    if [ "$2" = -X ] && [ "$3" = POST ]; then   # add a sub-issue: -F sub_issue_id=<id> -F replace_parent=true
      id="$(printf '%s\n' "$@" | sed -n 's/^sub_issue_id=//p')"; rp="$(printf '%s\n' "$@" | sed -n 's/^replace_parent=//p')"
      db | jq -e --argjson id "$id" 'any(.[]; .number + 90000 == $id)' > /dev/null || { echo "HTTP 404" >&2; exit 1; }
      [ "$rp" = true ] || { echo "HTTP 422: the sub-issue has a parent" >&2; exit 1; }
      [ -e "$S/lose-move" ] || { jq --argjson id "$id" --arg p "$n" 'map(if .number + 90000 == $id then .parent = $p else . end)' "$S/db.json" > "$S/db.tmp" && mv "$S/db.tmp" "$S/db.json"; }
      echo '{}'; exit 0
    fi
    case "$ep" in
      */sub_issues)
        db | jq -c --arg p "$n" --argjson noid "$noid" --argjson nosum "$nosum" "$view"' [$all[] | select(.parent == $p) | one] | if length == 0 then [[]] else map([.]) end' ;;
      */dependencies/blocked_by)
        for b in $(db | jq -r --argjson n "$n" '.[] | select(.number == $n) | .blocked_by[]'); do
          printf '{"number":%s,"state":"%s","repository_url":"https://api.github.com/repos/michaelatsey/saas-btp"}\n' "$b" "$(state "$b")"
        done | jq -cs 'if length == 0 then [[]] else map([.]) end' ;;
      *) [ -e "$S/fail-read-$n" ] && { echo "HTTP 502" >&2; exit 1; }
         db | jq -c --argjson n "$n" --argjson noid "$noid" --argjson nosum "$nosum" "$view"' first($all[] | select(.number == $n) | one) // {number: $n, state: "open", title: "?"}' ;;
    esac ;;
  *) echo "fake gh: unhandled: $*" >&2; exit 1 ;;
esac
STUB
chmod +x "$W/fakegh/gh"
fresh() { # a new fake store: issues listed for title lookup, existing issue numbers
  GHS="$W/gh-$1"; rm -rf "$GHS"; mkdir -p "$GHS"; export GHS
  echo 500 > "$GHS/next"; echo '[]' > "$GHS/db.json"; echo "${2:-[]}" > "$GHS/issues.json"
  touch "$GHS/exists-184"
}
FG() { DELIVER_BP_ROOT="$FR" DELIVER_BP_LABELS="$W/labels.json" PATH="$W/fakegh:$PATH" bash "$D" "$@"; }
T='Implement BP-777 (fixture process)'

# graph: no parent, an exact match among near-matches, two parents, the listing limit.
fresh g0 '[{"number":10,"title":"Implement BP-777 (fixture process) again"},{"number":11,"title":"implement BP-777 (fixture process)"}]'
FG graph BP-777 "$W/g0.json" > "$W/g0.out" 2>&1; expect "graph without a parent" 0 $?
[ "$(jq -c . "$W/g0.json")" = '{"parent":null}' ] && ok "graph: near-matches are not the parent" || ko "graph g0: $(cat "$W/g0.json")"
fresh g1 "[{\"number\":10,\"title\":\"$T again\"},{\"number\":42,\"title\":\"$T\"}]"
jq '. + [{number: 42, title: "x", state: "open", parent: "", labels: [], blocked_by: []},
         {number: 43, title: "s1", state: "open", parent: "42", labels: ["prio:high"], blocked_by: [184, 44]},
         {number: 44, title: "s2", state: "closed", parent: "42", labels: ["prio:low"], blocked_by: []}]' "$GHS/db.json" > "$GHS/t" && mv "$GHS/t" "$GHS/db.json"
echo closed > "$GHS/state-184"
FG graph BP-777 "$W/g1.json" > "$W/g1.out" 2>&1; expect "graph with a parent" 0 $?
[ "$(jq -c '[.parent.number, (.sub_issues | map(.number)), (.sub_issues[0].blocked_by | map("\(.number):\(.state)"))]' "$W/g1.json")" = '[42,[43,44],["184:closed","44:closed"]]' ] \
  && ok "graph: exact parent, every page of sub-issues and blockers, with their state" || ko "graph g1: $(cat "$W/g1.json")"
[ "$(jq -c '.sub_issues[0].labels' "$W/g1.json")" = '["prio:high"]' ] && ok "graph: label objects reduced to names" || ko "graph labels: $(jq -c . "$W/g1.json")"
FG next "$W/g1.json" | grep -qx 'next: /agent-delivery:fix-issue 43' && ok "graph then next names #43" || ko "graph then next"
fresh g2 "[{\"number\":42,\"title\":\"$T\"},{\"number\":43,\"title\":\"$T\"}]"
FG graph BP-777 "$W/g2.json" > "$W/g2.out" 2>&1; expect "graph with two parents stops" 2 $?
fresh g3 "$(jq -nc '[range(1000) | {number: ., title: "x"}]')"
FG graph BP-777 "$W/g3.json" > "$W/g3.out" 2>&1; expect "graph when the listing reaches its limit stops" 2 $?
fresh g4 '[]'
FG graph BP-777 "$W/g4.json" --parent 42 > "$W/g4.out" 2>&1; expect "graph --parent" 0 $?
grep -q '^issue list' "$GHS/calls" && ko "graph --parent looked the title up" || ok "graph --parent makes no title lookup"
FG graph BP-777 "$REPO/bp-issues.json" > /dev/null 2>&1; expect "graph refuses an output inside the repository" 2 $?
[ -e "$REPO/bp-issues.json" ] && { ko "graph wrote inside the repository"; rm -f "$REPO/bp-issues.json"; }

# create: dependency order, mapped blockers, external blocker passed through, verified.
fresh c1 '[]'; C="$W/c1"; cp -r "$V" "$C"
FG create "$C" BP-777 > "$W/c1.out" 2>&1; expect "create a valid breakdown" 0 $?
creates="$(grep '^issue create' "$GHS/calls")"
[ "$(sed -n 1p <<< "$creates" | grep -c -- "--title $T")" = 1 ] && ok "create: parent first" || ko "create order: $creates"
sed -n 2p <<< "$creates" | grep -q -- '--title Create the schema .*--parent 500' && ok "create: blocker a before b, under the parent" || ko "create: $creates"
sed -n 3p <<< "$creates" | grep -q -- '--parent 500 .*--blocked-by 501,184' && ok "create: blocked_by mapped to #501, external #184 passed through" || ko "create blockers: $creates"
[ "$(jq -c . "$C/created.json")" = '{"parent":500,"sub_issues":{"a":501,"b":502}}' ] && ok "create: numbers recorded" || ko "created.json: $(cat "$C/created.json")"
has "$W/c1.out" "create: verified" && ok "create: verified against GitHub" || ko "create verify: $(cat "$W/c1.out")"

# create refuses before any write: parent title exists, failing check, unknown label, external blocker not an issue.
refused() { # name expected-text
  if [ "$rc" = 2 ] && has "$W/$1.out" "$2" && ! grep -qs '^issue create' "$GHS/calls"; then ok "create refuses $1, nothing created"; else ko "create $1 (exit $rc): $(cat "$W/$1.out")"; fi
}
fresh c2 "[{\"number\":42,\"title\":\"$T\"}]"; C="$W/c2"; cp -r "$V" "$C"
FG create "$C" BP-777 > "$W/c2.out" 2>&1; rc=$?; refused c2 "already exists"
fresh c3 '[]'; C="$W/c3"; cp -r "$W/m-cycle" "$C"
FG create "$C" BP-777 > "$W/c3.out" 2>&1; rc=$?; refused c3 "fails check"
fresh c4 '[]'; C="$W/c4"; cp -r "$V" "$C"; jq '.sub_issues[1].labels = ["ctx:site", "type:chore", "prio:high"]' "$V/manifest.json" > "$C/manifest.json"
FG create "$C" BP-777 > "$W/c4.out" 2>&1; rc=$?; refused c4 'label "ctx:site" does not exist'
fresh c5 '[]'; rm -f "$GHS/exists-184"; C="$W/c5"; cp -r "$V" "$C"
FG create "$C" BP-777 > "$W/c5.out" 2>&1; rc=$?; refused c5 "blocker #184 is not an issue"

# create stops (9) on a failed call, and lists what GitHub holds under the parent.
fresh c6 '[]'; C="$W/c6"; cp -r "$V" "$C"; jq '.sub_issues[0].title = "Keep the request offline FAILME"' "$V/manifest.json" > "$C/manifest.json"
FG create "$C" BP-777 > "$W/c6.out" 2>&1; expect "create stops on a failed call" 9 $?
has "$W/c6.out" '"a": 501' && has "$W/c6.out" "#501 Create the schema" && ok "create: partial creation reported" || ko "create partial: $(cat "$W/c6.out")"
# create stops (9) when an issue exists without its planned blocker link.
fresh c7 '[]'; C="$W/c7"; cp -r "$V" "$C"; jq '.sub_issues[0].title = "Keep the request offline NOLINK"' "$V/manifest.json" > "$C/manifest.json"
FG create "$C" BP-777 > "$W/c7.out" 2>&1; expect "create detects a missing blocker link" 9 $?
has "$W/c7.out" "#502 b: blocked by nothing, planned michaelatsey/saas-btp#184, michaelatsey/saas-btp#501" && ok "create: missing link named" || ko "create nolink: $(cat "$W/c7.out")"
FG create "$REPO/.claude" BP-777 > /dev/null 2>&1; expect "create refuses a breakdown inside the repository" 2 $?
# create refuses when two issues already carry the parent title (the lookup's own stop is kept).
fresh c8 "[{\"number\":42,\"title\":\"$T\"},{\"number\":43,\"title\":\"$T\"}]"; C="$W/c8"; cp -r "$V" "$C"
FG create "$C" BP-777 > "$W/c8.out" 2>&1; rc=$?; refused c8 "2 issues are titled"
# create stops (9), not 2, when the read-back fails after the issues exist.
fresh c9 '[]'; touch "$GHS/fail-read-500"; C="$W/c9"; cp -r "$V" "$C"
FG create "$C" BP-777 > "$W/c9.out" 2>&1; expect "create: a failed read-back is a partial creation" 9 $?
has "$W/c9.out" '"b": 502' && ok "create: read-back failure still reports what was created" || ko "create c9: $(cat "$W/c9.out")"
# create keeps the number of an issue gh created before failing.
fresh c10 '[]'; C="$W/c10"; cp -r "$V" "$C"; jq '.sub_issues[0].title = "Keep the request offline HALFWAY"' "$V/manifest.json" > "$C/manifest.json"
FG create "$C" BP-777 > "$W/c10.out" 2>&1; expect "create: gh failing after creating" 9 $?
has "$W/c10.out" '"b": 502' && has "$W/c10.out" "gh failed after creating #502" && ok "create: issue created before the failure recorded" || ko "create c10: $(cat "$W/c10.out")"

# ---------------------------------------------------------------------------------------
# Features on GitHub: create with features, graph reading them back, and the extension of a
# parent created without them (SKILL.md, mode extend).
# ---------------------------------------------------------------------------------------
noweb() { ! grep -qsE '^(issue create|issue edit|api -X POST)' "$GHS/calls"; }  # no GitHub write

# create, new mode, with features: the parent, the features under it, each sub-issue under its
# feature or the parent.
fresh f1 '[]'; C="$W/f1"; cp -r "$VF" "$C"
FG create "$C" BP-776 > "$W/f1.out" 2>&1; expect "create a breakdown with features" 0 $?
creates="$(grep '^issue create' "$GHS/calls")"
sed -n 2p <<< "$creates" | grep -q -- '--title Sign in through the field application .*--parent 500' && ok "create: feature under the parent" || ko "create f1 feature: $creates"
sed -n 3p <<< "$creates" | grep -q -- '--parent 500 .*--blocked-by 501' && ok "create: feature blocked by its feature" || ko "create f1 feature blocker: $creates"
sed -n 4p <<< "$creates" | grep -q -- '--title Create the schema .*--parent 500' && ok "create: shared work under the parent" || ko "create f1 shared: $creates"
sed -n 6p <<< "$creates" | grep -q -- '--title Sign in from the field application .*--parent 501 .*--blocked-by 504' && ok "create: client sub-issue under its feature" || ko "create f1 client: $creates"
[ "$(jq -c .features "$C/created.json")" = '{"sign-in":501,"profile":502}' ] && ok "create: features recorded" || ko "created f1: $(cat "$C/created.json")"
has "$W/f1.out" "create: verified" && ok "create: features verified against GitHub" || ko "create f1 verify: $(cat "$W/f1.out")"

# graph reads features back: features listed with their blockers, sub-issues with their feature.
FG graph BP-776 "$W/gf.json" --parent 500 > "$W/gf.out" 2>&1; expect "graph with features" 0 $?
[ "$(jq -c '[(.features | map(.number)), (.features[1].blocked_by | map(.number))]' "$W/gf.json")" = '[[501,502],[501]]' ] \
  && ok "graph: features and their blockers" || ko "graph features: $(jq -c .features "$W/gf.json")"
[ "$(jq -c '[.sub_issues[] | [.number, .feature]] | sort' "$W/gf.json")" = '[[503,null],[504,501],[505,501],[506,502]]' ] \
  && ok "graph: each sub-issue with its feature" || ko "graph members: $(jq -c '.sub_issues | map([.number, .feature])' "$W/gf.json")"
[ "$(jq -c '.sub_issues[] | select(.number == 503) | [.id, .repository, (.body | length > 0)]' "$W/gf.json")" = '[90503,"michaelatsey/saas-btp",true]' ] \
  && ok "graph: ids, repository and bodies kept" || ko "graph ids: $(jq -c '.sub_issues[] | select(.number == 503)' "$W/gf.json")"
[ "$(PATH="$W/nogh:$PATH" bash "$D" mode "$W/gf.json")" = "mode: next" ] && ok "graph then mode: next" || ko "graph then mode"
jq 'map(if .number == 501 then .labels = ["ctx:access", "type:chore", "prio:high"] else . end)' "$GHS/db.json" > "$GHS/t" && cp "$GHS/db.json" "$GHS/db.keep" && mv "$GHS/t" "$GHS/db.json"
FG graph BP-776 "$W/gf2.json" --parent 500 > "$W/gf2.out" 2>&1; expect "graph refuses a non-story issue with sub-issues" 2 $?
cp "$GHS/db.keep" "$GHS/db.json"
jq '. + [{number: 520, title: "deep", state: "open", parent: "504", labels: [], blocked_by: []}]' "$GHS/db.json" > "$GHS/t" && mv "$GHS/t" "$GHS/db.json"
FG graph BP-776 "$W/gf3.json" --parent 500 > "$W/gf3.out" 2>&1; expect "graph refuses nesting deeper than a feature" 2 $?
has "$W/gf3.out" "deeper than a feature" && ok "graph: deeper nesting named" || ko "graph deep: $(cat "$W/gf3.out")"
# Bodies larger than one command-line argument together (Linux limits one to 128 KiB): graph,
# and check of an extension against that graph, never pass them as arguments.
fresh big '[]'
jq -n --arg b "$(head -c 90000 /dev/zero | tr '\0' x)" '[{number: 700, title: "p", state: "open", parent: "", labels: [], body: $b, blocked_by: []},
  (range(701; 704) | {number: ., title: "s\(.)", state: "open", parent: "700", labels: ["prio:high"], body: $b, blocked_by: []})]' > "$GHS/db.json"
FG graph BP-776 "$W/gbig.json" --parent 700 > "$W/gbig.out" 2>&1; expect "graph with large bodies" 0 $?
[ "$(jq '[.sub_issues[].body | length] | add' "$W/gbig.json" 2>/dev/null)" = 270000 ] && ok "graph: large bodies kept whole" || ko "graph big: $(cat "$W/gbig.out")"

# A sub-issue of another repository: its sub-issues and blockers are read from that repository.
fresh xrepo '[]'
echo '[{"number":800,"title":"p","state":"open","parent":"","labels":[],"blocked_by":[]},{"number":801,"title":"s","state":"open","parent":"800","repository":"other/repo","labels":["prio:high"],"blocked_by":[]}]' > "$GHS/db.json"
FG graph BP-776 "$W/gxrepo.json" --parent 800 > "$W/gxrepo.out" 2>&1; expect "graph with a sub-issue of another repository" 0 $?
grep -q '^api --paginate --slurp repos/other/repo/issues/801/dependencies/blocked_by' "$GHS/calls" \
  && ok "graph: blockers read from the sub-issue's own repository" || ko "graph xrepo: $(cat "$GHS/calls")"

# The extension: BP-776's parent #600 exists, created without features or client sub-issues.
seed_ext() { # store-name
  fresh "$1" '[]'
  local p="$W/seed"; mkdir -p "$p"
  bodyc "$p/600.md" "All the sub-issues." "The client, until its platform is decided."
  bodyc "$p/601.md" "INV-FIX-02, contract.md §1."
  bodyc "$p/602.md" "BP776-AC-01, BP776-AC-03, contract.md §2."
  bodyc "$p/603.md" "BP776-AC-02, on the server."
  jq -n --rawfile b0 "$p/600.md" --rawfile b1 "$p/601.md" --rawfile b2 "$p/602.md" --rawfile b3 "$p/603.md" '[
    {number: 600, title: "Implement BP-776 (client fixture)", state: "open", parent: "", labels: ["ctx:access", "type:story", "prio:high"], body: $b0, blocked_by: []},
    {number: 601, title: "Create the schema", state: "closed", parent: "600", labels: ["ctx:access", "type:chore", "prio:high"], body: $b1, blocked_by: []},
    {number: 602, title: "Sign in on the server", state: "open", parent: "600", labels: ["ctx:access", "type:story", "prio:high"], body: $b2, blocked_by: [601]},
    {number: 603, title: "Edit the profile on the server", state: "open", parent: "600", labels: ["ctx:access", "type:story", "prio:normal"], body: $b3, blocked_by: [602]}]' > "$GHS/db.json"
}
seed_ext x0
XF="$W/extension"; rm -rf "$XF"; mkdir -p "$XF"
bodyc "$XF/parent.md" "All the sub-issues, the client parts included."
cp "$VF/sign-in.md" "$VF/profile.md" "$VF/sign-in-field.md" "$VF/profile-web.md" "$XF/"
FG graph BP-776 "$XF/graph.json" --parent 600 > "$W/x0.out" 2>&1; expect "graph of the parent to extend" 0 $?
[ "$(PATH="$W/nogh:$PATH" bash "$D" mode "$XF/graph.json")" = "mode: extend" ] && ok "mode: extend for the parent without features" || ko "mode ext"
cat > "$XF/manifest.json" <<'EOF'
{
  "bp": "BP-776",
  "parent": {"number": 600, "body": "parent.md"},
  "features": [
    {"key": "sign-in", "title": "Sign in through the field application", "labels": ["ctx:access", "type:story", "prio:high"], "body": "sign-in.md",
     "covers": ["BP776-AC-01", "BP776-AC-03"], "clients": ["field"], "blocked_by": []},
    {"key": "profile", "title": "Edit the profile through the web application", "labels": ["ctx:access", "type:story", "prio:normal"], "body": "profile.md",
     "covers": ["BP776-AC-02"], "clients": ["web"], "blocked_by": ["sign-in"]}
  ],
  "existing": [
    {"number": 601, "covers": ["INV-FIX-02", "contract.md §1"]},
    {"number": 602, "feature": "sign-in", "part": "server", "covers": ["BP776-AC-01", "BP776-AC-03", "contract.md §2"], "blocked_by": [184]},
    {"number": 603, "feature": "profile", "part": "server", "covers": ["BP776-AC-02"]}
  ],
  "sub_issues": [
    {"key": "sign-in-field", "title": "Sign in from the field application", "labels": ["ctx:access", "type:story", "prio:high"], "body": "sign-in-field.md",
     "feature": "sign-in", "part": "client:field", "blocked_by": [602], "covers": ["BP776-AC-01"]},
    {"key": "profile-web", "title": "Edit the profile in the web application", "labels": ["ctx:access", "type:story", "prio:normal"], "body": "profile-web.md",
     "feature": "profile", "part": "client:web", "blocked_by": [603], "covers": ["BP776-AC-02"]}
  ],
  "deferred": []
}
EOF
DR check "$XF" BP-776 > "$W/check-xf.out" 2>&1; expect "check a valid extension" 0 $?
has "$W/check-xf.out" "extension of #600: 3 existing sub-issue(s), 2 feature(s), 2 new sub-issue(s)" && ok "check: extension clean" || ko "check xf: $(cat "$W/check-xf.out")"
c="$W/xbig"; rm -rf "$c"; cp -r "$XF" "$c"
jq --arg pad "$(head -c 90000 /dev/zero | tr '\0' x)" '.parent.body += $pad | .sub_issues |= map(.body += $pad)' "$XF/graph.json" > "$c/graph.json"
DR check "$c" BP-776 > "$W/check-xbig.out" 2>&1; expect "check an extension whose graph holds large bodies" 0 $?

mutx() { # name expected-text manifest-jq [graph-jq]
  local c="$W/mx-$1"; rm -rf "$c"; cp -r "$XF" "$c"
  jq "$3" "$XF/manifest.json" > "$c/manifest.json"
  [ -n "${4:-}" ] && jq "$4" "$XF/graph.json" > "$c/graph.json"
  DR check "$c" BP-776 > "$c.out" 2>&1; local rc=$?
  if [ "$rc" = 8 ] && has "$c.out" "$2"; then ok "check fails on extension $1"; else ko "check extension $1 (exit $rc): $(cat "$c.out")"; fi
}
mutx client-missing     'feature sign-in lists client field but has no client:field sub-issue' 'del(.sub_issues[0])'
mutx existing-missing   '#601 of the graph is not listed in existing' 'del(.existing[0])'
mutx existing-unknown   'existing #699 is not a sub-issue of the graph' '.existing += [{"number": 699, "covers": []}]'
mutx existing-twice     'existing #603 listed twice' '.existing += [.existing[2]]'
mutx other-repository   'existing #601 belongs to other/repo, not michaelatsey/saas-btp' '.' '.sub_issues[0].repository = "other/repo"'
mutx already-grouped    'graph.json holds features already' '.' '.features = [{"number": 650, "title": "f", "state": "open", "labels": ["type:story"], "blocked_by": []}]'
mutx covers-not-named   '#602 covers BP776-AC-03 but its body does not name it' '.' '(.sub_issues[] | select(.number == 602) | .body) |= sub("BP776-AC-03, "; "")'
mutx parent-number      "parent: number 999 is not the graph's parent #600" '.parent.number = 999'
mutx deferred-not-stated "BP776-AC-01 is not stated in the parent's Out of scope" '.deferred = [{"id": "BP776-AC-01", "part": "client:field", "reason": "later"}]'
mutx feature-by-shared  'feature profile is blocked by sub-issue #601, not a feature' '.features[1].blocked_by = ["sign-in", 601]'
mutx existing-cross     '#603 is blocked by #602 of feature sign-in, but feature profile is not blocked by feature sign-in' '.features[1].blocked_by = []'
mutx existing-cycle     'dependencies: cycle among: #602, sign-in-field' '.existing[1].blocked_by = ["sign-in-field"]'
c="$W/mx-no-graph"; rm -rf "$c"; cp -r "$XF" "$c"; rm "$c/graph.json"
DR check "$c" BP-776 > "$c.out" 2>&1; expect "check refuses an extension without graph.json" 2 $?

# The gate: nothing is written before the reviewers' agreement on this exact breakdown, or the
# maintainer's recorded decision.
out() { # file verdict digest-hex [blocking-title]
  jq -n --arg v "$2" --arg d "$3" --arg t "${4:-}" '{verdict: $v,
    summary: ("Reviewed the breakdown." + (if $d == "" then "" else "\nbreakdown digest: " + $d end)),
    blocking_findings: (if $t == "" then [] else [{title: $t, detail: "d", location: null,
      basis: {kind: "requirement", reference: "r"}, priority: "P1", trigger: "t",
      consequence: "c", regression: false, recommendation: "x", escalation: null}] end),
    verification_obligations: [], resolutions: [], non_blocking_findings: [],
    read_markers: []}' > "$1"
}
# Issue #446: the review outputs built by out() follow the shared output schema, as the
# reviewers' outputs must (review.sh check, without the breakdown's own agreement rules).
# review.sh is the agent-delivery plugin's, called as agent-delivery-review: on the Bash tool's
# PATH while the plugin is enabled, and on PATH in CI from a checkout of the pinned commit
# (issue #460, ADR-ORG-016).
REVIEW="$(command -v agent-delivery-review || true)"
[ -n "$REVIEW" ] || ko "agent-delivery-review is on PATH (the agent-delivery plugin's bin/)"
[ -n "$REVIEW" ] || REVIEW=false
out "$W/schema-approve.json" approve "$(printf '%064d' 0)"
out "$W/schema-block.json" block "$(printf '%064d' 0)" "A defect"
"$REVIEW" check "$W/schema-approve.json" > "$W/schema-approve.out" 2>&1
expect "out(): an approval follows the review output schema" 0 $?
"$REVIEW" check "$W/schema-block.json" > "$W/schema-block.out" 2>&1
expect "out(): a blocking review follows the review output schema" 0 $?
xrun() { # name [create options...]  -> exit code in $rc, output in $W/<name>.out
  local name="$1"; shift
  FG create "$C" BP-776 "$@" > "$W/$name.out" 2>&1; rc=$?
}
gated() { # name expected-text
  if [ "$rc" = 2 ] && has "$W/$1.out" "$2" && noweb; then ok "create refuses $1, nothing written"; else ko "create $1 (exit $rc): $(cat "$W/$1.out")"; fi
}
xfresh() { seed_ext "$1"; C="$W/$1"; rm -rf "$C"; cp -r "$XF" "$C"; dg="$(DR digest "$C" | sed 's/^breakdown digest: //')"; }
xfresh x1; xrun x1; gated x1 "created only on agreement"
xfresh x2; out "$W/x2-c.json" block "$dg" "A defect"; out "$W/x2-x.json" approve "$dg"
xrun x2 --agreed "$W/x2-c.json" "$W/x2-x.json"; gated x2 "does not approve"
xfresh x3; out "$W/x3-c.json" approve ""; out "$W/x3-x.json" approve "$dg"
xrun x3 --agreed "$W/x3-c.json" "$W/x3-x.json"; gated x3 "carries no breakdown digest"
xfresh x4; out "$W/x4-c.json" approve "$dg"; out "$W/x4-x.json" approve "$dg"; sed -i 's/It holds\./It holds, changed./' "$C/profile.md"
xrun x4 --agreed "$W/x4-c.json" "$W/x4-x.json"; gated x4 "answers another breakdown"
xfresh x5; out "$W/x5-c.json" approve "$dg"; jq --arg o "$(printf '%064d' 0)" '.summary += "\nbreakdown digest: " + $o' "$W/x5-c.json" > "$W/x5-c2.json"; out "$W/x5-x.json" approve "$dg"
xrun x5 --agreed "$W/x5-c2.json" "$W/x5-x.json"; gated x5 "answers another breakdown"
xfresh x6; out "$W/x6-c.json" approve "$dg"; out "$W/x6-x.json" approve "$dg"
jq 'map(if .number == 602 then .body += "\nEdited." else . end)' "$GHS/db.json" > "$GHS/t" && mv "$GHS/t" "$GHS/db.json"
xrun x6 --agreed "$W/x6-c.json" "$W/x6-x.json"; gated x6 "GitHub changed since graph.json was read"
xfresh x7; out "$W/x7-c.json" approve "$dg"; out "$W/x7-x.json" approve "$dg"
jq 'map(if .number == 603 then .state = "closed" else . end)' "$GHS/db.json" > "$GHS/t" && mv "$GHS/t" "$GHS/db.json"
xrun x7 --agreed "$W/x7-c.json" "$W/x7-x.json"; gated x7 "GitHub changed since graph.json was read"

# On agreement: the parent's body replaced, the features created, the existing sub-issues moved
# under their feature with replace_parent, the client sub-issues created under their feature with
# their blockers, the existing sub-issues' new blockers added, then verified.
xfresh x8; out "$W/x8-c.json" approve "$dg"; out "$W/x8-x.json" approve "$dg"
xrun x8 --agreed "$W/x8-c.json" "$W/x8-x.json"; expect "create an extension on agreement" 0 $rc
calls="$(cat "$GHS/calls")"
grep -q -- '^issue edit 600 --body-file' <<< "$calls" && ok "extension: parent body replaced" || ko "x8 body: $calls"
[ "$(jq -r '.[] | select(.number == 600) | .body' "$GHS/db.json")" = "$(cat "$C/parent.md")" ] && ok "extension: the revised body is on GitHub" || ko "x8 body content"
grep -q -- '^issue create --title Sign in through the field application .*--parent 600' <<< "$calls" && ok "extension: feature under the parent" || ko "x8 feature: $calls"
grep -qx -- 'api -X POST -F sub_issue_id=90602 -F replace_parent=true repos/{owner}/{repo}/issues/500/sub_issues' <<< "$calls" \
  && ok "extension: existing sub-issue moved with replace_parent" || ko "x8 move: $calls"
grep -q -- '^issue create --title Sign in from the field application .*--parent 500 .*--blocked-by 602' <<< "$calls" \
  && ok "extension: client sub-issue under its feature, blocked by the existing server sub-issue" || ko "x8 client: $calls"
grep -qx -- 'issue edit 602 --add-blocked-by 184' <<< "$calls" && ok "extension: blocker added to an existing sub-issue" || ko "x8 add: $calls"
grep -q -- '--body-file .*60[1-3]' <<< "$(grep '^issue edit 60[1-3]' <<< "$calls")" && ko "extension edited an existing body" || ok "extension: no existing body edited"
[ "$(jq -c '[.agreement.by, .agreement.digest == "'"$dg"'", .moved["602"], .moved["603"], .features["sign-in"]]' "$C/created.json")" = '["reviewers",true,500,501,500]' ] \
  && ok "extension: agreement, moves and features recorded" || ko "x8 created: $(cat "$C/created.json")"
has "$W/x8.out" "create: verified" && ok "extension: verified against GitHub" || ko "x8 verify: $(cat "$W/x8.out")"
# A move GitHub lost is found by the read-back.
xfresh x9; touch "$GHS/lose-move"; out "$W/x9-c.json" approve "$dg"; out "$W/x9-x.json" approve "$dg"
xrun x9 --agreed "$W/x9-c.json" "$W/x9-x.json"; expect "create: a lost move is a partial creation" 9 $rc
has "$W/x9.out" "#602: under the parent, planned feature #500" && ok "extension: lost move named" || ko "x9: $(cat "$W/x9.out")"

# The maintainer's decision at the ceiling: a decision file carrying the digest and a decision for
# each remaining blocking finding, recorded as the maintainer's, never as an approval.
decision() { # file digest-hex [finding-title]
  { printf 'breakdown digest: %s\n\n## Maintainer'"'"'s message\nGo ahead: the remaining finding is accepted.\n\n' "$2"
    [ -n "${3:-}" ] && printf 'finding: %s\ndecision: accepted, recorded on the parent\n' "$3"; true; } > "$1"
}
xfresh x10; out "$W/x10-c.json" block "$dg" "A defect"; out "$W/x10-x.json" approve "$dg"; decision "$W/x10-d.md" "$dg" "A defect"
xrun x10 --decided "$W/x10-d.md" "$W/x10-c.json" "$W/x10-x.json"; expect "create on the maintainer's decision" 0 $rc
[ "$(jq -c '[.agreement.by, .agreement.decision]' "$C/created.json")" = '["maintainer","x10-d.md"]' ] \
  && ok "decision: recorded as the maintainer's" || ko "x10 created: $(cat "$C/created.json")"
xfresh x11; out "$W/x11-c.json" block "$dg" "A defect"; out "$W/x11-x.json" approve "$dg"; decision "$W/x11-d.md" "$dg"
xrun x11 --decided "$W/x11-d.md" "$W/x11-c.json" "$W/x11-x.json"; gated x11 'no decision for the blocking finding "A defect"'
xfresh x12; out "$W/x12-c.json" block "$dg" "A defect"; out "$W/x12-x.json" approve "$dg"; decision "$W/x12-d.md" "$(printf '%064d' 0)" "A defect"
xrun x12 --decided "$W/x12-d.md" "$W/x12-c.json" "$W/x12-x.json"; gated x12 "x12-d.md does not carry the current breakdown digest"
xfresh x13; out "$W/x13-c.json" approve "$dg"; out "$W/x13-x.json" approve "$dg"
xrun x13 --decided "$REPO/decision.md" "$W/x13-c.json" "$W/x13-x.json"; gated x13 "inside the repository"
# The maintainer's decision may change the breakdown: the decision file then carries the
# current digest and the reviewed one, which the outputs carry.
xfresh x14; out "$W/x14-c.json" block "$dg" "A defect"; out "$W/x14-x.json" approve "$dg"; reviewed="$dg"
sed -i 's/It holds\./It holds, as the maintainer decided./' "$C/profile.md"; dg="$(DR digest "$C" | sed 's/^breakdown digest: //')"
decision "$W/x14-d.md" "$dg" "A defect"; printf 'reviewed digest: %s\n' "$reviewed" >> "$W/x14-d.md"
xrun x14 --decided "$W/x14-d.md" "$W/x14-c.json" "$W/x14-x.json"; expect "create on a decision that changed the breakdown" 0 $rc
[ "$(jq -c '[.agreement.by, .agreement.digest == "'"$dg"'", .agreement.reviewed == "'"$reviewed"'"]' "$C/created.json")" = '["maintainer",true,true]' ] \
  && ok "decision: current and reviewed digests recorded" || ko "x14 created: $(cat "$C/created.json")"
xfresh x15; out "$W/x15-c.json" approve "$dg"; out "$W/x15-x.json" approve "$dg"; reviewed="$dg"
sed -i 's/It holds\./It holds, changed./' "$C/profile.md"; dg="$(DR digest "$C" | sed 's/^breakdown digest: //')"; decision "$W/x15-d.md" "$dg"
xrun x15 --decided "$W/x15-d.md" "$W/x15-c.json" "$W/x15-x.json"; gated x15 "does not name the reviewed digest"
# An output that is not a review output (review.sh check, exit 5) is covered by its own decision.
xfresh x16; out "$W/x16-c.json" approve "$dg"; printf 'not json' > "$W/x16-x.json"; decision "$W/x16-d.md" "$dg"
xrun x16 --decided "$W/x16-d.md" "$W/x16-c.json" "$W/x16-x.json"; gated x16 "x16-x.json is not a review output"
printf 'invalid output: x16-x.json\ndecision: the second reviewer'"'"'s output is set aside\n' >> "$W/x16-d.md"
xrun x16b --decided "$W/x16-d.md" "$W/x16-c.json" "$W/x16-x.json"; expect "create on a decision covering an invalid output" 0 $rc
# The ids for the moves come from GitHub as read before the writes, not from graph.json.
xfresh x17; jq '.sub_issues |= map(del(.id))' "$C/graph.json" > "$C/g" && mv "$C/g" "$C/graph.json"; dg="$(DR digest "$C" | sed 's/^breakdown digest: //')"
out "$W/x17-c.json" approve "$dg"; out "$W/x17-x.json" approve "$dg"
xrun x17 --agreed "$W/x17-c.json" "$W/x17-x.json"; expect "create moves with the ids GitHub holds" 0 $rc
grep -qx -- 'api -X POST -F sub_issue_id=90602 -F replace_parent=true repos/{owner}/{repo}/issues/500/sub_issues' "$GHS/calls" \
  && ok "extension: move by the live id" || ko "x17: $(cat "$W/x17.out")"
# The decision file holds the maintainer's message (N14); both outputs answer one breakdown; a
# sub-issue to move has an id on GitHub; an --agreed output is a review output.
xfresh x18; out "$W/x18-c.json" block "$dg" "A defect"; out "$W/x18-x.json" approve "$dg"
printf 'breakdown digest: %s\n\n## Maintainer'"'"'s message\n\nfinding: A defect\ndecision: accepted\n' "$dg" > "$W/x18-d.md"
sed -i '/^## Maintainer/,/^finding:/{/^finding:/!{/^## Maintainer/!d}}' "$W/x18-d.md"
xrun x18 --decided "$W/x18-d.md" "$W/x18-c.json" "$W/x18-x.json"; gated x18 "holds no maintainer's message"
xfresh x19; out "$W/x19-c.json" block "$dg" "A defect"; out "$W/x19-x.json" approve "$(printf '%064d' 1)"; decision "$W/x19-d.md" "$dg" "A defect"
xrun x19 --decided "$W/x19-d.md" "$W/x19-c.json" "$W/x19-x.json"; gated x19 "the review outputs answer different breakdowns"
xfresh x20; echo '[602]' > "$GHS/no-id"; out "$W/x20-c.json" approve "$dg"; out "$W/x20-x.json" approve "$dg"
xrun x20 --agreed "$W/x20-c.json" "$W/x20-x.json"; gated x20 "GitHub gave no id for #602"
xfresh x21; out "$W/x21-c.json" approve "$dg"; printf 'not json' > "$W/x21-x.json"
xrun x21 --agreed "$W/x21-c.json" "$W/x21-x.json"; gated x21 "x21-x.json is not a review output"
xfresh x22; xrun x22 --approved "$W/x21-c.json"; gated x22 "usage: create"
# Outputs in the shape of ADR-ORG-010 (#396): an approval that resolves its earlier finding
# passes the gate; one that leaves it unresolved (verdict block) does not.
xfresh x40; out "$W/x40-c.json" approve "$dg"; out "$W/x40-x.json" approve "$dg"
for f in "$W/x40-c.json" "$W/x40-x.json"; do
  jq '. + {verification_obligations: [], resolutions: [{finding_id: "X1", status: "resolved", evidence: "e"}]}' "$f" > "$f.t" && mv "$f.t" "$f"
done
xrun x40 --agreed "$W/x40-c.json" "$W/x40-x.json"; expect "create on an approval with resolutions" 0 $rc
xfresh x41; out "$W/x41-c.json" approve "$dg"; out "$W/x41-x.json" approve "$dg"
jq '. + {verdict: "block", verification_obligations: [], resolutions: [{finding_id: "X1", status: "unresolved", evidence: "e"}]}' "$W/x41-x.json" > "$W/x41-x.t" && mv "$W/x41-x.t" "$W/x41-x.json"
xrun x41 --agreed "$W/x41-c.json" "$W/x41-x.json"; gated x41 "does not approve"
# A blocker that cannot be added to an existing sub-issue: a partial creation (9).
xfresh x23; touch "$GHS/fail-add-blocked"; out "$W/x23-c.json" approve "$dg"; out "$W/x23-x.json" approve "$dg"
xrun x23 --agreed "$W/x23-c.json" "$W/x23-x.json"; expect "create: a failed blocker addition is a partial creation" 9 $rc
has "$W/x23.out" "the blockers of #602 could not be added" && has "$W/x23.out" "create: sub-issues GitHub lists under feature #500, by title:" \
  && ok "create: partial listing names the sub-issues under each feature" || ko "x23: $(cat "$W/x23.out")"
# check of an extension: graph.json that graph did not write; a parent without its body; a graph
# whose parent has another title.
c="$W/mx-bad-graph"; rm -rf "$c"; cp -r "$XF" "$c"; echo '{"x":1}' > "$c/graph.json"
DR check "$c" BP-776 > "$c.out" 2>&1; expect "check refuses a graph.json graph did not write" 2 $?
mutx parent-no-body     'an extension names the parent by its number and its revised body' 'del(.parent.body)'
mutx graph-title        'graph: parent #600 is titled "Implement something else"' '.' '.parent.title = "Implement something else"'

# One-line guards: a --decided output without a digest; the live re-read failing before any
# write; create without manifest.json, or with an output file that does not exist; graph when
# GitHub reports no sub_issues_summary.
xfresh x24; out "$W/x24-c.json" block "$dg" "A defect"; out "$W/x24-x.json" approve ""; decision "$W/x24-d.md" "$dg" "A defect"
xrun x24 --decided "$W/x24-d.md" "$W/x24-c.json" "$W/x24-x.json"; gated x24 "x24-x.json carries no breakdown digest, or several"
xfresh x25; touch "$GHS/fail-read-600"; out "$W/x25-c.json" approve "$dg"; out "$W/x25-x.json" approve "$dg"
xrun x25 --agreed "$W/x25-c.json" "$W/x25-x.json"; gated x25 "the parent #600 and its sub-issues could not be read again"
xfresh x26; rm "$C/manifest.json"; xrun x26; gated x26 "no manifest.json in the breakdown directory"
xfresh x27; out "$W/x27-c.json" approve "$dg"; xrun x27 --agreed "$W/x27-c.json" "$W/x27-missing.json"; gated x27 "no such file: x27-missing.json"
fresh nosum '[]'; touch "$GHS/no-summary"
echo '[{"number":900,"title":"p","state":"open","parent":"","labels":[],"blocked_by":[]},
       {"number":901,"title":"f","state":"open","parent":"900","labels":["type:story","prio:high"],"blocked_by":[]},
       {"number":902,"title":"s","state":"open","parent":"901","labels":["prio:high"],"blocked_by":[]},
       {"number":903,"title":"t","state":"open","parent":"900","labels":["prio:high"],"blocked_by":[]}]' > "$GHS/db.json"
FG graph BP-776 "$W/gnosum.json" --parent 900 > "$W/gnosum.out" 2>&1; expect "graph without sub_issues_summary" 0 $?
[ "$(jq -c '[(.features | map(.number)), ([.sub_issues[] | [.number, .feature]] | sort)]' "$W/gnosum.json")" = '[[901],[[902,901],[903,null]]]' ] \
  && grep -q 'issues/903/sub_issues' "$GHS/calls" && ok "graph: without the summary, each sub-issue's sub-issues are listed" || ko "graph nosum: $(cat "$W/gnosum.out")"

# The extension run, in the skill's order (SKILL.md, steps 2 to 9), on the test BP whose parent
# exists without client sub-issues. Deriving the breakdown is the run's judgment (step 4): the test
# supplies a breakdown that only regroups the existing sub-issues, then the derived one, and checks
# each mechanical guarantee around them.
seed_ext run; echo '[{"number":600,"title":"Implement BP-776 (client fixture)"}]' > "$GHS/issues.json"
RD="$W/run"; rm -rf "$RD"; mkdir -p "$RD"
FG graph BP-776 "$RD/bp-issues.json" > "$W/run-graph.out" 2>&1; expect "run, step 2: graph finds the parent by its title" 0 $?
[ "$(PATH="$W/nogh:$PATH" bash "$D" mode "$RD/bp-issues.json")" = "mode: extend" ] && ok "run, step 2: mode extend" || ko "run mode"
cp -r "$XF" "$RD/breakdown"; cp "$RD/bp-issues.json" "$RD/breakdown/graph.json"
jq '.sub_issues = []' "$XF/manifest.json" > "$RD/breakdown/manifest.json"
DR check "$RD/breakdown" BP-776 > "$W/run-check1.out" 2>&1; rc=$?
[ "$rc" = 8 ] && has "$W/run-check1.out" "feature sign-in lists client field but has no client:field sub-issue" \
  && has "$W/run-check1.out" "feature profile lists client web but has no client:web sub-issue" \
  && ok "run, step 5: a breakdown that only regroups is refused until the client sub-issues are derived" || ko "run check1 (exit $rc): $(cat "$W/run-check1.out")"
cp "$XF/manifest.json" "$RD/breakdown/manifest.json"
DR check "$RD/breakdown" BP-776 > "$W/run-check2.out" 2>&1; expect "run, step 5: the derived breakdown is clean" 0 $?
FG create "$RD/breakdown" BP-776 > "$W/run-create1.out" 2>&1; rc=$?
[ "$rc" = 2 ] && noweb && ok "run, before step 7: create writes nothing" || ko "run create1 (exit $rc): $(cat "$W/run-create1.out")"
rd="$(DR digest "$RD/breakdown" | sed 's/^breakdown digest: //')"
out "$RD/breakdown-c1-claude.json" approve "$rd"; out "$RD/breakdown-c1-codex.json" approve "$rd"
FG create "$RD/breakdown" BP-776 --agreed "$RD/breakdown-c1-claude.json" "$RD/breakdown-c1-codex.json" > "$W/run-create2.out" 2>&1
expect "run, step 8: created on agreement" 0 $?
FG graph BP-776 "$RD/bp-issues.json" --parent "$(jq .parent "$RD/breakdown/created.json")" > /dev/null 2>&1
[ "$(PATH="$W/nogh:$PATH" bash "$D" mode "$RD/bp-issues.json")" = "mode: next" ] && ok "run, step 9: the next run names sub-issues" || ko "run mode next"
echo closed > "$GHS/state-184"; FG graph BP-776 "$RD/bp-issues.json" --parent 600 > /dev/null 2>&1
PATH="$W/nogh:$PATH" bash "$D" next "$RD/bp-issues.json" > "$W/run-next.out" 2>&1
line "$W/run-next.out" "next: /agent-delivery:fix-issue 602" && ok "run, step 9: the first feature's server sub-issue named" || ko "run next: $(cat "$W/run-next.out")"

# In new mode the gate is optional, and verified when given.
fresh f2 '[]'; C="$W/f2"; cp -r "$VF" "$C"; out "$W/f2-c.json" approve "$(printf '%064d' 0)"; out "$W/f2-x.json" approve "$(printf '%064d' 0)"
FG create "$C" BP-776 --agreed "$W/f2-c.json" "$W/f2-x.json" > "$W/f2.out" 2>&1; rc=$?; gated f2 "answers another breakdown"

echo
echo "deliver.test.sh: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
