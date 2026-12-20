#!/usr/bin/env bash
# Mechanical checks of the fix-issue agreement review (ADR-ORG-004 section 1, and the
# agreement rule of ADR-ORG-010). SKILL.md says when each one runs; this file only says
# what each one does.
#
#   review.sh scan    <input>                  0 clean, 3 secret-shaped value found,
#                                              9 a path of the repository found
#   review.sh guard   <record>                 writes the working-tree fingerprint
#   review.sh compare <before> <after>         0 identical, 4 different
#   review.sh check   <output.json> [<ids>] [--markers <input.markers>]
#       0 valid and consistent, 5 invalid or inconsistent, 7 the validator itself failed;
#       <ids>: the identifiers the input asked this reviewer to resolve, one per line
#       (identifier, then optionally a tab and a title); without it, none.
#       --markers: the markers file `mark` wrote for the input; the output's read_markers
#       must be every one of them, in order, and nothing else (ADR-ORG-013).
#   review.sh ids     <prefix> <output.json|invalid>
#       the identifiers of a first cycle's blocking findings: <prefix>1, <prefix>2 ...,
#       each followed by a tab, the finding's priority, a tab and its title; nothing for an
#       invalid output.
#   review.sh pending <obligations.json> <output.json|invalid>
#       the obligations of step 2 that this first-cycle diff-review output did not resolve,
#       in the format of ids, for that reviewer's second cycle (ADR-ORG-011, issue #423);
#       every obligation after an invalid output. 0, or 2 on usage.
#   review.sh mark    <input>
#       marks a reviewer's input in place (ADR-ORG-013): a line of its own,
#       read-marker-<ten random digits>, after every 200 lines and after the last one,
#       and the markers in order in <input>.markers. 0, or 2 on usage, a missing input, an
#       input inside the repository, or one already marked (a markers file or a marker
#       line), which is left as it was.
#   review.sh idsfile <ids> <prefix> [--obligations <obligations.json>]
#                     [--previous <output.json|invalid>]
#       writes one reviewer's identifiers file for one cycle (issue #445): the obligations
#       not resolved in its previous output (every one without --previous), as pending
#       prints them, then its previous output's blocking findings under <prefix>, as ids
#       prints them; an empty file when there is none. 0, or 2 on usage, a missing file or
#       an existing <ids>, which is never overwritten.
#   review.sh obligations <output.json>...
#       the verification obligations of step 2's outputs, as one JSON array, numbered
#       O1, O2 ... in the order of the files given.
#   review.sh obligations [<output.json>...] [--carry <plan-cycle-2 output.json>...]
#       with --carry, also the new P1s of the plan review's second cycle that are neither
#       regressions nor escalated, numbered after the obligations, each with
#       "origin": "plan-c2" and its finding's recommendation as criterion (ADR-ORG-012).
#   review.sh noids   <file>...                0 none, 10 a finding identifier found
#       a plan (or breakdown file) given to the reviewers names no finding identifier, C<n>,
#       X<n> or O<n> as a whole word (issue #422); each one found is named with its lines.
#   review.sh decide  <plan|diff|breakdown> <1|2> <claude.json|invalid> <codex.json|invalid>
#                     [<claude.ids> <codex.ids>]
#       the decision of a cycle on two outputs that passed check: one line
#       "decide: continue|revise|draft|stop", then its reasons. 0, or 2 on usage. The
#       identifiers files the second cycle gave each reviewer give the priority of an
#       earlier identifier it left unresolved: at the diff review's second cycle, an open P1
#       opens a draft, and one whose priority they do not give as P1 stops (ADR-ORG-011).
#       At the plan review's second cycle, a new P1 that is neither a regression nor
#       escalated is carried to step 7 as an obligation ("carried: " lines); an escalated
#       finding stops the plan and the diff at either cycle (ADR-ORG-012).
#   review.sh codex   <input> <output.json> <prefix> [<ids>]
#       scan, copy of the working tree, auth record, guard, codex exec on the copy under a
#       permission profile that denies the repository, guard, check (with <ids>, and
#       with --markers <input>.markers when `mark` marked the input).
#       0 approve or block (read the verdict), 2 refused (a .codex/ entry, an unusable
#       path, unreadable run bounds), 3 secret, 4 write, 5 invalid, 6 second reviewer
#       unavailable, 7 validator failed, 8 the call exceeded minutes_per_codex_review
#       (run_bounds of the repository profile, issues #370 and #460; AGENT_PROFILE overrides it, for tests),
#       9 the input holds a path of the repository (issue #381).
#
# Paths are resolved once, from the caller's directory. Every path this script writes or
# validates (guard records, outputs, codex prefixes and inputs, identifiers files) must be
# outside the repository (exit 2 otherwise). One exception: after the guard comparison,
# `codex` appends one line per call to .claude/logs/runs/codex-calls.jsonl, ignored by git,
# for the run record of issue #371 (RUN_LOG_DIR overrides the directory, for tests).

set -euo pipefail

# The repository is the work tree the review runs in, not the plugin's, which may be installed
# elsewhere; the schema ships with the plugin, next to this script (issue #460).
HERE="$(cd "$(dirname "$(realpath "$0")")" && pwd)"
REPO="${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null)}"
[ -n "$REPO" ] || { echo "review.sh: not inside a git work tree" >&2; exit 2; }
SCHEMA="$HERE/review-output.schema.json"
BOUNDS="${AGENT_PROFILE:-$REPO/.claude/agent-profile.json}"
RUN_LOG="${RUN_LOG_DIR:-$REPO/.claude/logs/runs}/codex-calls.jsonl"

die() { echo "review.sh: $2" >&2; exit "$1"; }

# Resolve a path once, from the caller's directory; every later use is absolute.
abs() { realpath -m -- "$1"; }

outside_repo() {
  local p
  p="$(realpath -m -- "$1")"
  case "$p/" in "$REPO"/*) die 2 "refused, inside the repository: $p" ;; esac
}

# Shapes of secret values. Each pattern is written so that it does not match its own
# text: the character right after each literal prefix is a bracket or a parenthesis,
# which the pattern itself does not accept there. The OpenAI prefix must start a word,
# so that kebab-case words ending in "sk-" ("risk-assessment-...") do not match.
SECRET_PATTERNS=(
  'openai-key|(^|[^A-Za-z0-9_-])sk-(proj-|svcacct-|admin-)?[A-Za-z0-9_-]{20,}'
  'github-token|gh[pousr]_[A-Za-z0-9]{36,}'
  'github-app-token|ghs_[0-9]+_[A-Za-z0-9_-]+[.][A-Za-z0-9_-]+[.][A-Za-z0-9_-]+'
  'github-pat|github_pat_[A-Za-z0-9_]{22,}'
  'private-key|-----BEGIN ([A-Z0-9]+ )*PRIVATE KEY-----'
  'jwt|eyJ[A-Za-z0-9_-]{10,}[.]eyJ[A-Za-z0-9_-]{10,}[.][A-Za-z0-9_-]{10,}'
)

cmd_scan() {
  local input="$1" found=0 entry name re lines
  [ -f "$input" ] || die 2 "no such input: $input"
  for entry in "${SECRET_PATTERNS[@]}"; do
    name="${entry%%|*}"; re="${entry#*|}"
    # Print the pattern name and line numbers only, never the matched value.
    lines="$(grep -n -E -e "$re" -- "$input" | cut -d: -f1 | paste -sd, -)" || true
    if [ -n "$lines" ]; then
      echo "scan: $name shape at line(s) $lines of $input"
      found=1
    fi
  done
  if [ "$found" -eq 1 ]; then
    echo "scan: STOP, input not sent"
    return 3
  fi
  scan_repo_paths "$input" || return 9
  echo "scan: clean ($input)"
}

# The repository's paths reach Codex only as the keys of the profile that denies them
# (issue #381): an input holding one, typically in test or build output, is refused. The
# paths are those the profile denies (repo_paths, below). A path counts when it is followed
# by a character that cannot continue a file name, so that a sibling such as <root>-dv2
# is not taken for the root.
scan_repo_paths() {
  local input="$1" paths p lines hits=""
  paths="$(repo_paths)" || die 2 "could not list the paths to deny for $REPO"
  [ -n "$paths" ] || die 2 "no path to deny for $REPO"
  while IFS= read -r p; do
    # A literal search (index), never a pattern: the path is passed through the
    # environment, which awk does not unescape.
    lines="$(P="$p" awk '{ s = $0; p = ENVIRON["P"]
        while ((i = index(s, p)) > 0) {
          if (substr(s, i + length(p), 1) !~ /[A-Za-z0-9._-]/) { print NR; break }
          s = substr(s, i + 1) } }' "$input" | paste -sd, -)" || true
    if [ -n "$lines" ]; then hits="$hits${hits:+,}$lines"; fi
  done <<< "$paths"
  [ -n "$hits" ] || return 0
  hits="$(tr ',' '\n' <<< "$hits" | sort -nu | paste -sd, -)"
  echo "scan: repository path at line(s) $hits of $input"
  echo "scan: input not sent; rebuild it with the repository root replaced by ."
  return 1
}

# Fingerprint: git status of tracked and untracked files, and the sha256 of every file
# git does not ignore. Ignored files are not hashed: they include the secret files that
# .claude/settings.json denies to Claude.
cmd_guard() {
  local record="$1"
  outside_repo "$record"
  {
    echo "# git status --porcelain=v1 --untracked-files=all"
    git -C "$REPO" status --porcelain=v1 --untracked-files=all
    echo "# sha256 of tracked and untracked, non-ignored files"
    (cd "$REPO" && git ls-files -z --cached --others --exclude-standard --deduplicate \
      | xargs -0 -r sh -c 'for f; do [ -f "$f" ] && printf "%s\0" "$f"; done; true' _ \
      | xargs -0 -r sha256sum --)
  } > "$record"
  echo "guard: $(basename "$record") files=$(grep -c '^[0-9a-f]\{64\} ' "$record" || true) digest=$(sha256sum "$record" | cut -c1-16)"
}

cmd_compare() {
  local before="$1" after="$2"
  if diff -u "$before" "$after" > /dev/null; then
    echo "guard: unchanged ($(basename "$before") = $(basename "$after"))"
  else
    echo "guard: CHANGED during the review, STOP"
    diff -u "$before" "$after" | grep -E '^[+-][^+-]' || true
    return 4
  fi
}

# A reviewer's output that is not JSON, or that the schema rejects, is the reviewer's
# (5). A validator that cannot run at all is not (7): the step stops for the maintainer.
# Beyond the schema (ADR-ORG-010): the verdict agrees with the blocking findings and the
# resolutions, a P0 is never an obligation, and the resolutions answer exactly the
# identifiers the input listed.
cmd_check() {
  local out="$1" ids="${2:-}" markers="${3:-}" rc=0 log arc=0 want got missing extra p0 nwant ngot
  outside_repo "$out"
  if [ -n "$ids" ]; then [ -f "$ids" ] || die 2 "no such identifiers file: $ids"; fi
  if [ -n "$markers" ]; then [ -f "$markers" ] || die 2 "no such markers file: $markers"; fi
  [ -s "$out" ] || { echo "check: no output at $out"; return 5; }
  case "$out" in *.json) ;; *) die 2 "output must end in .json: $out" ;; esac
  echo "check: $(basename "$out") sha256 $(sha256sum "$out" | cut -c1-16)"
  if ! jq -e . "$out" > /dev/null 2>&1; then
    echo "check: INVALID, not a JSON document, counts as one blocking finding"
    return 5
  fi
  echo "check: pnpm $(pnpm --version 2>/dev/null || echo unavailable), ajv-cli 5.0.0"
  log="$(cd "$REPO" && pnpm dlx ajv-cli@5.0.0 validate --spec=draft2020 --strict=true \
        -s "$SCHEMA" -d "$out" 2>&1)" || arc=$?
  printf '%s\n' "$log"
  if [ "$arc" -eq 0 ] && grep -qxF "$out valid" <<< "$log"; then
    :
  elif grep -qxF "$out invalid" <<< "$log"; then
    echo "check: INVALID against $SCHEMA, counts as one blocking finding"
    rc=5
  else
    echo "check: VALIDATOR FAILED (exit $arc), not the reviewer's output, STOP"
    return 7
  fi
  [ "$rc" -eq 0 ] || return "$rc"
  if ! jq -e '(.verdict == "block") == ((.blocking_findings | length) > 0 or any(.resolutions[]; .status == "unresolved"))' "$out" > /dev/null; then
    echo "check: INCONSISTENT, verdict $(jq -r .verdict "$out") with $(jq '.blocking_findings | length' "$out") blocking finding(s) and $(jq '[.resolutions[] | select(.status == "unresolved")] | length' "$out") unresolved, counts as one blocking finding"
    return 5
  fi
  p0="$(jq -r '.verification_obligations[] | select(.priority == "P0") | .title' "$out")"
  if [ -n "$p0" ]; then
    echo "check: INVALID, a P0 is always blocking, never an obligation (ADR-ORG-010): $(paste -sd';' <<< "$p0"), counts as one blocking finding"
    return 5
  fi
  if [ -n "$markers" ]; then
    nwant="$(grep -c . "$markers" || true)"; ngot="$(jq '.read_markers | length' "$out")"
    if ! jq -e --argjson want "$(grep . "$markers" | jq -R . | jq -s .)" \
         '.read_markers == $want' "$out" > /dev/null; then
      echo "check: INVALID read markers: $ngot returned, $nwant in the input, not every one in order (ADR-ORG-013), counts as one blocking finding"
      return 5
    fi
    echo "check: read markers: $ngot of $nwant"
  fi
  want="$( { [ -z "$ids" ] || cut -f1 "$ids"; } | sed '/^[[:space:]]*$/d' | sort)"
  got="$(jq -r '.resolutions[].finding_id' "$out" | sort)"
  missing="$(comm -23 <(printf '%s\n' "$want" | sed '/^$/d') <(printf '%s\n' "$got" | sed '/^$/d') | paste -sd, -)"
  extra="$(comm -13 <(printf '%s\n' "$want" | sed '/^$/d' | sort -u) <(printf '%s\n' "$got" | sed '/^$/d') | paste -sd, -)"
  if [ -n "$missing" ] || [ -n "$extra" ]; then
    echo "check: INVALID resolutions:${missing:+ not answered $missing;}${extra:+ not asked or answered twice $extra;} counts as one blocking finding"
    return 5
  fi
  echo "check: verdict $(jq -r .verdict "$out"), blocking $(jq '.blocking_findings | length' "$out"), obligations $(jq '.verification_obligations | length' "$out"), resolved $(jq '[.resolutions[] | select(.status == "resolved")] | length' "$out") of $(jq '.resolutions | length' "$out"), non-blocking $(jq '.non_blocking_findings | length' "$out")"
}

# The identifiers of a first cycle's blocking findings, which the second cycle's input
# gives that reviewer and its output must resolve (ADR-ORG-010). An invalid output has
# none: its check error goes to the reviewer as its earlier finding, without one.
cmd_ids() {
  local prefix="$1" out="$2"
  case "$prefix" in ""|*[!A-Z]*) die 2 "prefix must be capital letters: $prefix" ;; esac
  [ "$out" = invalid ] && return 0
  [ -f "$out" ] || die 2 "no such output: $out"
  jq -r --arg p "$prefix" '.blocking_findings | to_entries[] | "\($p)\(.key + 1)\t\(.value.priority)\t\(.value.title)"' "$out"
}

# The obligations step 2 hands to step 7, from every step-2 output that passed check.
cmd_obligations() {
  local f carry=0 obl='[]' car='[]'
  local -a plain=() carried=()
  for f in "$@"; do
    if [ "$f" = --carry ]; then carry=1; continue; fi
    [ -f "$f" ] || die 2 "no such output: $f"
    if [ "$carry" = 1 ]; then carried+=("$f"); else plain+=("$f"); fi
  done
  [ ${#plain[@]} -eq 0 ] || obl="$(jq -s '[.[].verification_obligations[]]' "${plain[@]}")"
  # ADR-ORG-012: a new P1 of the plan review's second cycle, neither a regression nor
  # escalated, carried to step 7 as an obligation; its criterion is its recommendation
  [ ${#carried[@]} -eq 0 ] || car="$(jq -s '[.[].blocking_findings[]
      | select(.priority == "P1" and (.regression | not) and .escalation == null)
      | {title, detail, location, basis, priority, criterion: .recommendation, origin: "plan-c2"}]' "${carried[@]}")"
  jq -n --argjson a "$obl" --argjson b "$car" '$a + $b | to_entries | map({id: "O\(.key + 1)"} + .value)'
}

# The obligations a reviewer did not resolve at the diff review's first cycle, which its
# second cycle is asked again; one it resolved then is not asked again, and a revision that
# breaks it is a regression (ADR-ORG-011). An invalid output resolved nothing.
cmd_pending() {
  local obl="$1" out="$2" resolved='[]'
  [ -f "$obl" ] || die 2 "no such obligations file: $obl"
  if [ "$out" != invalid ]; then
    [ -f "$out" ] || die 2 "no such output: $out"
    resolved="$(jq -c '[.resolutions[] | select(.status == "resolved") | .finding_id]' "$out")"
  fi
  jq -r --argjson done "$resolved" '.[] | select(.id as $i | $done | index($i) | not)
    | "\(.id)\t\(.priority)\t\(.title)"' "$obl"
}

# Read markers (ADR-ORG-013): the reviewer subagent reads its input from a file, and nothing
# but these markers shows that it read all of it. A marker is a line of its own, random,
# that only reading the file gives: one after every MARK_EVERY lines, one after the last.
MARK_EVERY=200
MARKER_RE='read-marker-[0-9]{10}'
cmd_mark() {
  local input="$1" markers="$1.markers" lines count i m tmp mtmp
  outside_repo "$input"
  [ -f "$input" ] || die 2 "no such input: $input"
  [ -e "$markers" ] && die 2 "already marked, not marked again: $markers exists"
  grep -qxE -e "$MARKER_RE" -- "$input" && die 2 "already marked, not marked again: $input holds read markers"
  lines="$(awk 'END { print NR }' "$input")"
  count=$(( lines / MARK_EVERY + 1 ))
  mtmp="$(mktemp)"; tmp="$(mktemp)"
  i=0
  while [ "$i" -lt "$count" ]; do
    m="read-marker-$(od -An -N8 -tu8 /dev/urandom | tr -dc '0-9' | tail -c 10)"
    [ "${#m}" -eq 22 ] || continue
    grep -qxF -e "$m" -- "$mtmp" "$input" && continue
    printf '%s\n' "$m" >> "$mtmp"; i=$((i + 1))
  done
  if ! awk -v every="$MARK_EVERY" -v mfile="$mtmp" '
        BEGIN { while ((getline m < mfile) > 0) mk[++n] = m }
        { print; if (NR % every == 0) print mk[++k] }
        END { print mk[++k]; if (k != n) exit 1 }' "$input" > "$tmp"; then
    rm -f "$tmp" "$mtmp"; die 2 "cannot mark $input"
  fi
  mv "$tmp" "$input"; mv "$mtmp" "$markers"
  echo "mark: $count read marker(s) in $input, listed in $markers"
}

# The identifiers file of one reviewer for one cycle, written by the tooling rather than by
# the agent, which left it empty at the diff review's first cycle (issue #445): the
# obligations it has not resolved, then its own earlier blocking findings.
cmd_idsfile() {
  local ids="$1" prefix="$2" obl="" prev="" tmp
  shift 2
  case "$prefix" in ""|*[!A-Z]*) die 2 "prefix must be capital letters: $prefix" ;; esac
  while [ $# -gt 0 ]; do
    case "$1" in
      --obligations) [ $# -ge 2 ] || die 2 "--obligations needs a file"; obl="$2"; shift 2 ;;
      --previous)    [ $# -ge 2 ] || die 2 "--previous needs a file or invalid"; prev="$2"; shift 2 ;;
      *) die 2 "unknown option: $1" ;;
    esac
  done
  outside_repo "$ids"
  [ -e "$ids" ] && die 2 "$ids exists, not overwritten"
  [ -z "$obl" ] || [ -f "$obl" ] || die 2 "no such obligations file: $obl"
  [ -z "$prev" ] || [ "$prev" = invalid ] || [ -f "$prev" ] || die 2 "no such output: $prev"
  tmp="$(mktemp)"
  if [ -n "$obl" ] && ! cmd_pending "$obl" "${prev:-invalid}" >> "$tmp"; then
    rm -f "$tmp"; die 2 "cannot read the obligations in $obl"
  fi
  if [ -n "$prev" ] && ! cmd_ids "$prefix" "$prev" >> "$tmp"; then
    rm -f "$tmp"; die 2 "cannot read the blocking findings in $prev"
  fi
  mv "$tmp" "$ids"
  echo "idsfile: $(grep -c . "$ids") identifier(s) in $ids"
}

# A finding identifier in the plan leads a reviewer to answer it in its resolutions, although
# its input did not list it for that reviewer, and check refuses the output (issue #422). What
# the author changed for each finding goes only in that reviewer's own section of its input.
FINDING_ID='[CXO][0-9]+'
cmd_noids() {
  local f found=0 ids lines
  for f in "$@"; do [ -f "$f" ] || die 2 "no such file: $f"; done
  for f in "$@"; do
    ids="$(grep -owE -e "$FINDING_ID" -- "$f" | sort -uV | paste -sd, -)" || true
    if [ -n "$ids" ]; then
      lines="$(grep -nwE -e "$FINDING_ID" -- "$f" | cut -d: -f1 | paste -sd, -)" || true
      echo "noids: finding identifier(s) $ids at line(s) $lines of $f"
      found=1
    else
      echo "noids: clean ($f)"
    fi
  done
  [ "$found" -eq 0 ] && return 0
  echo "noids: rebuild it without them; what was changed for a finding goes only in its reviewer's own section"
  return 10
}

# The decision of a cycle (ADR-ORG-010, rules 3 to 8), on outputs that passed check; an
# output that did not is given as "invalid" and counts as one blocking finding. An
# obligation outside step 2 counts as a blocking P1 that is not a regression.
cmd_decide() {
  local step="$1" cycle="$2" f all n stop="" draft="" revise="" obl=0 ids pri
  local usage="usage: decide <plan|diff|breakdown> <1|2> <claude.json|invalid> <codex.json|invalid> [<claude.ids> <codex.ids>]"
  case "$step" in plan|diff|breakdown) ;; *) die 2 "$usage" ;; esac
  case "$cycle" in 1|2) ;; *) die 2 "a step has two cycles at most (ADR-ORG-010): $cycle" ;; esac
  case $# in 4|6) ;; *) die 2 "$usage" ;; esac
  local -a idsf=("" "")
  if [ $# -eq 6 ]; then
    for f in "$5" "$6"; do [ -f "$f" ] || die 2 "no such identifiers file: $f"; done
    idsf=("$5" "$6")
  fi
  all='[]'
  for n in claude codex; do
    f="$3"; shift
    if [ "$n" = claude ]; then ids="${idsf[0]}"; else ids="${idsf[1]}"; fi
    # each identifier the cycle listed, with its priority when the file gives one
    pri='{}'
    [ -z "$ids" ] || pri="$(jq -Rn '[inputs | split("\t") | select(length >= 2)
        | if (.[1] | test("^P[01]$")) then {(.[0]): {priority: .[1], title: (.[2:] | join("\t"))}}
          else {(.[0]): {priority: null, title: (.[1:] | join("\t"))}} end] | add // {}' < "$ids")"
    if [ "$f" = invalid ]; then
      all="$(jq -c --arg n "$n" '. + [{who: $n, kind: "invalid", title: "(check exit 5)"}]' <<< "$all")"
      continue
    fi
    [ -f "$f" ] || die 2 "no such output: $f"
    all="$(jq -c --arg n "$n" --arg step "$step" --slurpfile o "$f" '. +
      [$o[0].blocking_findings[] | {who: $n, kind: "blocking", priority, regression, title,
         escalation: (.escalation // null)}] +
      [$o[0].verification_obligations[] | if $step == "plan"
         then {who: $n, kind: "obligation", priority, title}
         else {who: $n, kind: "blocking", priority, regression: false, title} end] +
      [$o[0].resolutions[] | select(.status == "unresolved") | .finding_id as $id
         | {who: $n, kind: "unresolved", priority: ($pri[$id].priority // null),
            title: ([$id, ($pri[$id].title // empty)] | join(" "))}]' --argjson pri "$pri" <<< "$all")"
  done
  obl="$(jq '[.[] | select(.kind == "obligation")] | length' <<< "$all")"
  local carried=""
  # ADR-ORG-012: an escalated finding stops the plan and the diff at either cycle, since no
  # revision answers it
  if [ "$step" != breakdown ]; then
    stop="$(jq -r '.[] | select(.kind == "blocking" and .escalation != null)
      | "\(.who): escalated \(.escalation) \(.priority) \(.title)"' <<< "$all")"
  fi
  if [ "$cycle" = 1 ]; then
    revise="$(jq -r '.[] | select(.kind != "obligation") | "\(.who): \(.kind) \(.priority // "") \(.title)"' <<< "$all")"
  else
    # ADR-ORG-011: at the diff review, a P1 left open (new, earlier or an obligation) goes
    # to a draft; a P0, a regression, an invalid output, or an unresolved identifier whose
    # priority is not given as P1 stops. The plan and the breakdown keep ADR-ORG-010.
    # ADR-ORG-012: at the plan review, a new P1 that is neither a regression nor escalated
    # is carried to step 7 as an obligation; the breakdown keeps ADR-ORG-010.
    stop="$stop${stop:+$'\n'}$(jq -r --arg step "$step" '.[] | select(.kind == "invalid"
        or (.kind == "unresolved" and ($step != "diff" or .priority != "P1"))
        or (.kind == "blocking" and (.priority == "P0" or .regression or $step == "breakdown")))
      | "\(.who): \(.kind) \(.priority // "") \(.title)"' <<< "$all")"
    draft="$(jq -r --arg step "$step" '.[] | select($step == "diff" and .priority == "P1"
        and ((.kind == "blocking" and (.regression | not) and .escalation == null) or .kind == "unresolved"))
      | "\(.who): \(if .kind == "unresolved" then "unresolved P1" else "open P1" end) \(.title)"' <<< "$all")"
    carried="$(jq -r --arg step "$step" '.[] | select($step == "plan" and .kind == "blocking"
        and .priority == "P1" and (.regression | not) and .escalation == null)
      | "\(.who): P1 \(.title)"' <<< "$all")"
  fi
  stop="$(sed '/^$/d' <<< "$stop")"
  if [ -n "$stop" ]; then echo "decide: stop"; printf '%s\n' "$stop" | sed 's/  */ /g; s/^/reason: /'
  elif [ -n "$revise" ]; then echo "decide: revise"; printf '%s\n' "$revise" | sed 's/  */ /g; s/^/reason: /'
  elif [ -n "$draft" ]; then echo "decide: draft"; printf '%s\n' "$draft" | sed 's/^/reason: /'
  else echo "decide: continue"
       [ -z "$carried" ] || printf '%s\n' "$carried" | sed 's/^/carried: /'
       obl=$((obl + $(grep -c . <<< "$carried" || true))); fi
  echo "obligations: $obl"
}

# Which authentication the run uses. `codex login status` prints the active mode
# (Codex docs, developer commands); it is reduced to a label so that no part of a
# credential reaches the record. Environment variables are reported by name only.
auth_record() {
  local status rc label v names=""
  status="$(codex login status 2>&1)" && rc=0 || rc=$?
  if   grep -qi 'not logged in' <<< "$status"; then label="not logged in"
  elif grep -qi 'chatgpt'       <<< "$status"; then label="ChatGPT login"
  elif grep -qi 'api key'       <<< "$status"; then label="API key"
  elif grep -qi 'access token'  <<< "$status"; then label="access token"
  else label="unrecognised"; fi
  for v in OPENAI_API_KEY CODEX_API_KEY CODEX_ACCESS_TOKEN; do
    [ -n "${!v:-}" ] && names="$names $v"
  done
  echo "auth: login status '$label' (exit $rc); CODEX_HOME=${CODEX_HOME:-default ~/.codex}; credential variables set:${names:- none}"
}

# The second reviewer reads the repository through a copy, never the repository itself
# (issue #192). Codex's legacy read-only sandbox reads the whole file system, so the copy
# alone would leave the git-ignored files readable by absolute path: the run also selects a
# permission profile that extends :read-only and denies every path reaching the repository.
# Permission profiles are dropped when --sandbox or sandbox_mode is given (Codex docs,
# Permissions), so the call passes neither.
PROFILE="fix-issue-review"
COPY=""; LIST=""
cleanup_copy() { rm -rf -- ${COPY:+"$COPY"} ${LIST:+"$LIST"}; COPY=""; LIST=""; }

unescape() { printf '%b' "${1//\\/\\0}"; }            # mountinfo octal escapes (\040)
under() { [ "$2" = / ] || [ "$1" = "$2" ] || case "$1" in "$2"/*) true ;; *) false ;; esac; }
strip() { if [ "$2" = / ]; then [ "$1" = / ] || printf '%s' "$1"; else printf '%s' "${1#"$2"}"; fi; }
pjoin() { local p; if [ "$1" = / ]; then p="$2"; else p="$1$2"; fi; printf '%s\n' "${p:-/}"; }

# The directories to deny: this worktree, every other worktree of the same repository (a
# run from a linked worktree must not reach the main checkout's ignored files), and the
# common git directory when it lies outside them all. It runs on the left of `|| die`,
# where bash turns set -e off: each git output is captured on its own and checked, so that
# a failing git call stops the run instead of shortening the list.
repo_roots() {
  local worktrees roots common r inside_one=0
  worktrees="$(git -C "$REPO" worktree list --porcelain)" || return 1
  roots="$( { printf '%s\n' "$REPO"; sed -n 's/^worktree //p' <<< "$worktrees"; } | sort -u)" || return 1
  common="$(git -C "$REPO" rev-parse --path-format=absolute --git-common-dir)" || return 1
  [ -n "$common" ] || return 1
  common="$(realpath -m -- "$common")" || return 1
  while IFS= read -r r; do under "$common" "$r" && inside_one=1; done <<< "$roots"
  printf '%s\n' "$roots"
  [ "$inside_one" -eq 1 ] || printf '%s\n' "$common"
}

# Every path that reaches a directory in this mount namespace, from /proc/self/mountinfo
# (id parent major:minor root mount-point ...). A mount of the directory's file system
# reaches it when its root is an ancestor of the directory's path in that file system (on
# WSL2, / and /mnt/wslg/distro); a mount whose root lies inside the directory shows part of
# it, and is denied whole.
mount_paths() {
  local target="$1" id parent dev root mp rest best_mp="" best_dev="" best_root="" inside
  while read -r id parent dev root mp rest; do
    mp="$(unescape "$mp")"
    if under "$target" "$mp" && [ "${#mp}" -ge "${#best_mp}" ]; then
      best_mp="$mp"; best_dev="$dev"; best_root="$(unescape "$root")"
    fi
  done < /proc/self/mountinfo
  [ -n "$best_dev" ] || die 2 "no mount found for $target in /proc/self/mountinfo"
  inside="$(pjoin "$best_root" "$(strip "$target" "$best_mp")")"
  while read -r id parent dev root mp rest; do
    [ "$dev" = "$best_dev" ] || continue
    root="$(unescape "$root")"; mp="$(unescape "$mp")"
    if under "$inside" "$root"; then pjoin "$mp" "$(strip "$inside" "$root")"
    elif under "$root" "$inside"; then printf '%s\n' "$mp"
    fi
  done < /proc/self/mountinfo
}

repo_paths() {
  local r
  repo_roots | while IFS= read -r r; do mount_paths "$r"; done | sort -u
}

# The copy: every file git does not ignore (tracked and untracked, deleted ones skipped),
# archived without recursion so that a listed directory brings nothing it holds, and with
# symlinks kept as links. It lives in its own mktemp -d, outside the repository and the
# scratch directory, and is removed on every exit.
make_copy() {
  local scratch="$1"
  COPY="$(mktemp -d "${TMPDIR:-/tmp}/fix-issue-review.XXXXXXXX")"; LIST="$(mktemp)"
  trap cleanup_copy EXIT
  outside_repo "$COPY"
  case "$COPY/" in "$scratch"/*) die 2 "refused, copy inside the scratch directory: $COPY" ;; esac
  # One listing, checked and then archived as it is.
  (cd "$REPO" && git ls-files -z --cached --others --exclude-standard --deduplicate \
    | while IFS= read -r -d '' f; do
        if [ -e "$f" ] || [ -L "$f" ]; then printf '%s\0' "$f"; fi
      done) > "$LIST"
  # A .codex/ in the copy is project config to Codex: a sandbox_mode there drops the profile.
  if grep -qzE '(^|/)\.codex(/|$)' "$LIST"; then
    die 2 "refused, the copy would hold a .codex/ entry, which Codex loads as project config"
  fi
  (cd "$REPO" && tar --null --no-recursion -T "$LIST" -cf -) | tar -xf - -C "$COPY"
  echo "copy: $(tr -cd '\0' < "$LIST" | wc -c) files (tracked and untracked, not ignored) in $COPY"
}

# One line per Codex call for the run record (#371): when, which step and cycle the prefix
# names (<step>-c<n>-codex), the exit code and the tokens Codex reported. A failure to log
# never changes the review's result.
log_call() { # prefix rc
  local base step="" cycle="null" tokens="null" t
  base="$(basename "$1")"
  if [[ "$base" =~ ^(.+)-c([0-9]+)-codex$ ]]; then step="${BASH_REMATCH[1]}"; cycle="${BASH_REMATCH[2]}"; fi
  t="$(grep -A1 -m1 -E '^tokens used' "$1.stderr" 2>/dev/null | tail -1 | tr -cd '0-9' || true)"
  if [ -n "$t" ]; then tokens="$t"; fi
  mkdir -p "$(dirname "$RUN_LOG")" 2>/dev/null \
    && jq -cn --argjson at "$(date +%s)" --arg step "$step" --argjson cycle "$cycle" --argjson exit "$2" --argjson tokens "$tokens" \
         '{at_epoch: $at, step: (if $step == "" then null else $step end), cycle: $cycle, exit: $exit, tokens: $tokens}' \
         >> "$RUN_LOG" 2>/dev/null || echo "codex: call not logged for the run record"
}

cmd_codex() {
  local input="$1" out="$2" prefix="$3" ids="${4:-}" rc=0 wrc=0 p paths fs="" denied=""
  outside_repo "$input"; outside_repo "$out"; outside_repo "$prefix"
  case "$out" in *.json) ;; *) die 2 "output must end in .json: $out" ;; esac
  rm -f -- "$out"

  # Nothing reaches codex, not even `codex login status`, before the scan: 3 for a
  # secret-shaped value, 9 for a path of the repository.
  cmd_scan "$input" || return $?

  local minutes
  minutes="$(jq -er '.run_bounds.minutes_per_codex_review | select(type == "number" and . > 0)' "$BOUNDS" 2>/dev/null)" \
    || die 2 "cannot read a positive minutes_per_codex_review from $BOUNDS"

  # The denied paths go to Codex as TOML keys, through -c only, never in the prompt. They
  # are collected first, so that a failure while finding them (a git call in repo_roots,
  # a mount in mount_paths, both reaching here through pipefail) stops the run instead of
  # shortening the list.
  paths="$(repo_paths)" || die 2 "could not list the paths to deny for $REPO"
  while IFS= read -r p; do
    case "$p" in *[\"\\]*|*[[:cntrl:]]*) die 2 "refused, path unusable as a TOML key: $p" ;; esac
    fs="$fs${fs:+,}\"$p\"=\"deny\""; denied="$denied${denied:+, }$p"
  done <<< "$paths"
  [ -n "$fs" ] || die 2 "no path to deny for $REPO"

  echo "codex: $(codex --version 2>&1 | grep -m1 -E '^codex-cli' || echo 'version unknown')"
  auth_record
  echo "permissions: profile $PROFILE extends :read-only, no --sandbox; denied: $denied"
  # The guard comes first, so that an edit made while the copy is taken shows in the
  # comparison after the run.
  cmd_guard "$prefix.before"
  make_copy "$(dirname "$prefix")"
  # The schema goes with the copy Codex reads, whatever the plugin's own location.
  cp "$SCHEMA" "$COPY/.fix-issue-review-output.schema.json" || die 2 "cannot copy the output schema into the copy"

  (cd "$COPY" && timeout --kill-after=10s "${minutes}m" \
      codex exec --ephemeral --ignore-user-config --skip-git-repo-check -C "$COPY" \
      -c "permissions.$PROFILE.extends=\":read-only\"" \
      -c "permissions.$PROFILE.filesystem={$fs}" \
      -c "default_permissions=\"$PROFILE\"" \
      --output-schema "$COPY/.fix-issue-review-output.schema.json" -o "$out" - < "$input") \
      > "$prefix.stdout" 2> "$prefix.stderr" || rc=$?
  echo "codex: exit $rc"
  cleanup_copy
  echo "copy: removed"

  cmd_guard "$prefix.after"
  cmd_compare "$prefix.before" "$prefix.after" || wrc=$?

  echo "codex: $(grep -m1 -E '^workdir:' "$prefix.stderr" || echo 'workdir: not printed')"
  echo "codex: $(grep -m1 -E '^(sandbox|permissions):' "$prefix.stderr" || echo 'sandbox: not printed')"
  echo "codex: model $(grep -m1 -E '^model:' "$prefix.stderr" | sed 's/^model:[[:space:]]*//' || true)"
  echo "codex: tokens used $(grep -A1 -m1 -E '^tokens used' "$prefix.stderr" | tail -1 | tr -d '[:space:]' || true)"
  log_call "$prefix" "$rc"

  [ "$wrc" -eq 0 ] || return 4
  if [ "$rc" -eq 124 ] || [ "$rc" -eq 137 ]; then
    echo "codex: TIMED OUT, bound minutes_per_codex_review reached: limit $minutes min, STOP, not retried"
    return 8
  fi
  if [ "$rc" -ne 0 ] || [ ! -s "$out" ]; then
    echo "codex: UNAVAILABLE (exit $rc, output $( [ -s "$out" ] && echo present || echo missing )), STOP, not retried"
    tail -5 "$prefix.stderr" | sed 's/^/codex stderr: /'
    return 6
  fi
  if [ -f "$input.markers" ]; then
    cmd_check "$out" "$ids" "$input.markers" || return $?
  else
    cmd_check "$out" "$ids" || return $?
  fi
}

case "${1:-}" in
  scan)    [ $# -eq 2 ] || die 2 "usage: scan <input>";                 cmd_scan "$(abs "$2")" ;;
  guard)   [ $# -eq 2 ] || die 2 "usage: guard <record>";               cmd_guard "$(abs "$2")" ;;
  compare) [ $# -eq 3 ] || die 2 "usage: compare <before> <after>";     cmd_compare "$(abs "$2")" "$(abs "$3")" ;;
  check)   usage_check="usage: check <output.json> [<ids>] [--markers <input.markers>]"
           [ $# -ge 2 ] || die 2 "$usage_check"
           check_out="$(abs "$2")"; check_ids=""; check_markers=""; shift 2
           while [ $# -gt 0 ]; do
             case "$1" in
               --markers) [ $# -ge 2 ] || die 2 "$usage_check"; check_markers="$(abs "$2")"; shift 2 ;;
               -*) die 2 "$usage_check" ;;
               *) [ -z "$check_ids" ] || die 2 "$usage_check"; check_ids="$(abs "$1")"; shift ;;
             esac
           done
           cmd_check "$check_out" "$check_ids" "$check_markers" ;;
  mark)    [ $# -eq 2 ] || die 2 "usage: mark <input>";                 cmd_mark "$(abs "$2")" ;;
  ids)     [ $# -eq 3 ] || die 2 "usage: ids <prefix> <output.json|invalid>"
           if [ "$3" = invalid ]; then cmd_ids "$2" invalid; else cmd_ids "$2" "$(abs "$3")"; fi ;;
  idsfile) [ $# -ge 3 ] || die 2 "usage: idsfile <ids> <prefix> [--obligations <obligations.json>] [--previous <output.json|invalid>]"
           idsfile_args=("$(abs "$2")" "$3"); shift 3
           while [ $# -gt 0 ]; do
             case "$1" in
               --obligations|--previous)
                 [ $# -ge 2 ] || die 2 "$1 needs a value"
                 if [ "$2" = invalid ]; then idsfile_args+=("$1" invalid); else idsfile_args+=("$1" "$(abs "$2")"); fi
                 shift 2 ;;
               *) idsfile_args+=("$1"); shift ;;
             esac
           done
           cmd_idsfile "${idsfile_args[@]}" ;;
  obligations) [ $# -ge 2 ] || die 2 "usage: obligations [<output.json>...] [--carry <output.json>...]"; shift; cmd_obligations "$@" ;;
  pending)     [ $# -eq 3 ] || die 2 "usage: pending <obligations.json> <output.json|invalid>"
               if [ "$3" = invalid ]; then cmd_pending "$(abs "$2")" invalid; else cmd_pending "$(abs "$2")" "$(abs "$3")"; fi ;;
  noids)   [ $# -ge 2 ] || die 2 "usage: noids <file>..."; shift
           files=(); for f in "$@"; do files+=("$(abs "$f")"); done; cmd_noids "${files[@]}" ;;
  decide)  [ $# -eq 5 ] || [ $# -eq 7 ] || die 2 "usage: decide <plan|diff|breakdown> <1|2> <claude.json|invalid> <codex.json|invalid> [<claude.ids> <codex.ids>]"
           shift; cmd_decide "$@" ;;
  codex)   [ $# -eq 4 ] || [ $# -eq 5 ] || die 2 "usage: codex <input> <output.json> <prefix> [<ids>]"
           cmd_codex "$(abs "$2")" "$(abs "$3")" "$(abs "$4")" "${5:+$(abs "$5")}" ;;
  *) die 2 "usage: review.sh scan|guard|compare|mark|check|ids|obligations|pending|idsfile|noids|decide|codex ..." ;;
esac
