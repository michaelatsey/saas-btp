#!/usr/bin/env bash
# Mechanical part of the deliver-bp skill (issues #136, #296). SKILL.md says when each one
# runs; this file only says what each one does.
#
#   deliver.sh title  BP-XXX                           the parent issue's title
#   deliver.sh check  <dir> BP-XXX                     0 clean, 8 a DoR, coverage or feature item
#                                                      fails, 2 the repository's labels or, in an
#                                                      extension, graph.json unreadable
#   deliver.sh digest <dir>                            "breakdown digest: <sha256>" of <dir>
#   deliver.sh create <dir> BP-XXX [--agreed <claude.json> <codex.json>
#                                  | --decided <decision.md> <claude.json> <codex.json>]
#                                                      0 created and verified, 2 refused before
#                                                      any write, 9 partial or not as planned;
#                                                      an extension requires one of the two
#   deliver.sh graph  BP-XXX <out.json> [--parent N]   0 written, 2 refused
#   deliver.sh mode   <bp-issues.json>                 0 one `mode:` line (derive, extend, next)
#   deliver.sh next   <bp-issues.json>                 0 one `next:` line, 8 stop
#
# <dir> holds the breakdown: manifest.json and one Markdown body per issue (SKILL.md, step 4).
# Paths printed are relative to the repository or to <dir>, never absolute. Every file this
# script writes is outside the repository (exit 2 otherwise).
#
# DELIVER_BP_ROOT, for tests only, replaces the repository as the root the BP documents are
# read from. DELIVER_BP_LABELS, for tests only, names a file holding the repository's labels
# in the REST API's JSON form, read instead of GitHub. GitHub is reached through gh only, from the repository root.

set -euo pipefail

REPO="$(git -C "$(dirname "$(realpath "$0")")" rev-parse --show-toplevel)"
DOCS="${DELIVER_BP_ROOT:-$REPO}"
HEADINGS="Goal|Context|Scope|Out of scope|Done when|Proof"
LIST_LIMIT=1000

die() { echo "deliver.sh: $2" >&2; exit "$1"; }

outside_repo() {
  local p
  p="$(realpath -m -- "$1")"
  case "$p/" in "$REPO"/*) die 2 "refused, inside the repository: ${p#"$REPO"/}" ;; esac
}

# The BP folder, relative to the documents root: exactly one docs/business-processes/BP-XXX-*/.
bp_dir() {
  [[ "$1" =~ ^BP-[0-9]{3}$ ]] || die 2 "not a BP identifier: $1"
  local found=() d
  shopt -s nullglob
  for d in "$DOCS"/docs/business-processes/"$1"-*/; do found+=("${d%/}"); done
  shopt -u nullglob
  [ "${#found[@]}" -eq 1 ] || die 2 "expected exactly one docs/business-processes/$1-*/ folder, found ${#found[@]}"
  printf '%s\n' "${found[0]#"$DOCS"/}"
}

# The value of <key> in the front matter that opens <file>.
front() {
  awk -v k="$2" 'NR == 1 && $0 != "---" { exit } NR > 1 && $0 == "---" { exit }
                 NR > 1 && index($0, k ": ") == 1 { print substr($0, length(k) + 3); exit }' "$1"
}

cmd_title() {
  local rel t first
  rel="$(bp_dir "$1")"
  [ -f "$DOCS/$rel/process.md" ] || die 2 "no $rel/process.md"
  t="$(front "$DOCS/$rel/process.md" title)"
  [ -n "$t" ] || die 2 "no title in the front matter of $rel/process.md"
  # Lower-case after the first word (issues-convention.md section 1), except a leading acronym.
  first="${t:0:1}"
  [[ "${t:1:1}" =~ [[:upper:]] ]] || first="${first,}"
  printf 'Implement %s (%s%s)\n' "$1" "$first" "${t:1}"
}

# ---------------------------------------------------------------------------------------
# check
# ---------------------------------------------------------------------------------------

# The names of the repository's labels, one per line. A failed or empty read stops check
# (exit 2): it never passes without them.
repo_labels() {
  local raw names
  if [ -n "${DELIVER_BP_LABELS:-}" ]; then
    raw="$(cat -- "$DELIVER_BP_LABELS")" || die 2 "could not read the injected label list; check cannot pass"
  else
    raw="$(cd "$REPO" && gh api --paginate "repos/michaelatsey/saas-btp/labels?per_page=100")" \
      || die 2 "could not read the repository's labels; check cannot pass"
  fi
  names="$(jq -rs 'add // [] | .[].name' <<< "$raw" 2> /dev/null)" \
    || die 2 "the repository's labels could not be parsed; check cannot pass"
  [ -n "$names" ] || die 2 "the repository's label list is empty; check cannot pass"
  printf '%s\n' "$names"
}

FAILS=0
fail() { echo "check: FAIL $*"; FAILS=$((FAILS + 1)); }

# One "<heading>\t<non-blank lines>" per level-2 heading, outside code fences.
sections() {
  awk '/^```/ { f = !f; if (h != "") n++; next }
       !f && /^## / { if (h != "") print h "\t" n; h = $0; sub(/^## +/, "", h); sub(/[ \t]+$/, "", h); n = 0; next }
       h != "" && /[^[:space:]]/ { n++ }
       END { if (h != "") print h "\t" n }' "$1"
}

# The lines of one level-2 section of <file>, outside code fences.
section() {
  awk -v want="$2" '/^```/ { f = !f } !f && /^## / { h = $0; sub(/^## +/, "", h); sub(/[ \t]+$/, "", h); next }
                    h == want { print }' "$1"
}

# Does <file> name <id>, not as the prefix of a longer number (contract.md §1 is not §10)?
names() {
  local re
  re="$(printf '%s' "$2" | sed 's/[.[\*^$()+?{|]/\\&/g')"
  grep -qE -- "$re([^0-9]|$)" "$1"
}

check_issue() { # where body-file title labels-json ("-": the labels are not checked)
  local where="$1" body="$2" title="$3" labels="$4" want got empty offline l
  if [ ! -f "$body" ]; then fail "$where: body file $(basename "$body") not found"; return; fi
  case "$title" in *.) fail "$where: title ends with a period" ;; esac
  [ "$labels" = - ] && offline=false || offline="$(jq -r 'index("offline") != null' <<< "$labels")"
  want="$HEADINGS"; [ "$offline" = true ] && want="$want|Offline behavior"
  got="$(sections "$body" | cut -f1 | paste -sd'|' -)"
  [ "$got" = "$want" ] || fail "$where: headings are \"${got//|/, }\", expected \"${want//|/, }\""
  empty="$(sections "$body" | awk -F'\t' '$2 == 0 { print $1 }' | paste -sd, -)"
  [ -z "$empty" ] || fail "$where: empty section(s): $empty"
  grep -qF -- "$REL" "$body" || fail "$where: the body does not link $REL"
  [ "$labels" = - ] && return 0
  # Label rules, collected in this shell so that each failure is counted by fail().
  while IFS= read -r msg; do fail "$where: $msg"; done < <(jq -r '
    def count(p): [.[] | select(test(p))] | length;
    (if count("^ctx:") == 1 then empty else "exactly one ctx:* label, found \(count("^ctx:"))" end),
    (if count("^type:(story|spike|chore|bug)$") == 1 and count("^type:") == 1 then empty
     else "exactly one type:story|spike|chore|bug label" end),
    (if count("^prio:(critical|high|normal|low)$") == 1 and count("^prio:") == 1 then empty
     else "exactly one prio:critical|high|normal|low label" end),
    (.[] | select(test("^(ctx:[a-z-]+|type:[a-z]+|prio:[a-z]+|offline)$") | not) | "unexpected label \"\(.)\""),
    (group_by(.)[] | select(length > 1) | "label \"\(.[0])\" given twice")
  ' <<< "$labels")
  # Every label exists in the repository (the convention adds labels just-in-time, so the
  # repository, not a list in this script, is the reference).
  while IFS= read -r l; do
    grep -qxF -- "$l" <<< "$REPO_LABELS" || fail "$where: label \"$l\" does not exist in the repository"
  done < <(jq -r '.[]' <<< "$labels")
  return 0
}

# Creation order of <what> (sub_issues or features): each after the entries of the same list it
# is blocked by, ties in manifest order. Fails on a cycle.
order() {
  jq -r --arg what "${2:-sub_issues}" '
    [(.[$what] // [])[] | {k: .key, d: [(.blocked_by // [])[] | select(type == "string")]}] as $n
    | ([$n[].k]) as $keys
    | def step($done; $left):
        if ($left | length) == 0 then $done
        else
          [$left[] | . as $k | select(($n[] | select(.k == $k) | .d) | all(. as $x | ($keys | index($x)) == null or ($done | index($x)) != null))] as $ready
          | if ($ready | length) == 0 then error("cycle among: " + ($left | join(", ")))
            else step($done + [$ready[0]]; $left - [$ready[0]]) end
        end;
      step([]; $keys) | .[]' "$1"
}

# The client parts the contract's guarantor table marks: one "<identifier>\t<client>" per mark,
# "Client (both)" read as field and web (ADR-ARCH-059 decision 13 names two applications). The
# table is a lower bound: the contract's prose states client obligations too (SKILL.md, step 4).
client_marks() { # contract bpc
  awk -F'|' -v bpc="$2" '/^\|/ {
      id = $2; gsub(/^[ \t]+|[ \t]+$/, "", id)
      if (id !~ ("^" bpc "-AC-[0-9]+$") && id !~ /^INV-[A-Z]+-[0-9]+$/) next
      row = $0
      while (match(row, /Client \([a-z]+\)/)) { print id "\t" substr(row, RSTART + 8, RLENGTH - 9); row = substr(row, RSTART + RLENGTH) }
    }' "$1" \
  | awk -F'\t' '$2 == "both" { print $1 "\tfield"; print $1 "\tweb"; next } { print }' | awk '!seen[$0]++'
}

cmd_check() {
  local dir="$1" bp="$2" m shape bpc ids id s n where body title labels known err ext=false gr=/dev/null marks rules active
  local nf k x pbody
  outside_repo "$dir"
  REL="$(bp_dir "$bp")"
  m="$dir/manifest.json"
  [ -f "$m" ] || die 2 "no manifest.json in the breakdown directory"
  for f in process.md acceptance.md contract.md; do
    [ -f "$DOCS/$REL/$f" ] || die 2 "no $REL/$f"
  done
  if ! jq -e 'type == "object"' "$m" > /dev/null 2>&1; then fail "manifest.json is not a JSON object"; return 8; fi
  # An extension (SKILL.md, mode extend) lists the parent's existing sub-issues, and is checked
  # against the graph step 2 read, copied into the breakdown directory.
  if jq -e 'has("existing")' "$m" > /dev/null; then
    ext=true
    [ -f "$dir/graph.json" ] || die 2 "no graph.json in the breakdown directory; an extension is checked against the graph of step 2"
    jq -e '(.parent.number | type) == "number" and (.sub_issues | type) == "array"' "$dir/graph.json" > /dev/null 2>&1 \
      || die 2 "graph.json is not a graph written by deliver.sh graph"
    gr="$dir/graph.json"
  fi

  shape="$(jq -r --arg bp "$bp" --argjson ext "$ext" '
    def str: type == "string" and length > 0;
    def file: str and test("^[^/]") and (test("\\.\\.") | not);
    def kebab: type == "string" and test("^[a-z0-9][a-z0-9-]*$");
    def blockers: type == "array" and all(.[]; type == "string" or (type == "number" and . == floor and . > 0));
    def part: . == null or . == "server" or . == "client:field" or . == "client:web";
    def issue($w):
      if type != "object" then "\($w): not an object" else
        (if (.title | str) then empty else "\($w): no title" end),
        (if (.body | file) then empty else "\($w): body must name a file inside the breakdown directory" end),
        (if (.labels | type) == "array" and all(.labels[]; type == "string") then empty
         else "\($w): labels must be a list of names" end)
      end;
    (if .bp == $bp then empty else "manifest: bp is not \($bp)" end),
    (if $ext then
       (if (.parent | type) == "object" and (.parent.number | type) == "number" and (.parent.body | file) then empty
        else "parent: an extension names the parent by its number and its revised body, a file inside the breakdown directory" end)
     else (.parent | issue("parent")) end),
    (if (.sub_issues | type) == "array" and ((.sub_issues | length) > 0 or $ext) then
       .sub_issues | to_entries[] | .key as $i | .value as $s
       | if ($s | type) != "object" then "sub_issues[\($i)]: not an object" else
         ($s | issue("sub_issues[\($i)]")),
         (if ($s.key | kebab) then empty else "sub_issues[\($i)]: key missing or not kebab-case" end),
         (if ($s.blocked_by // [] | blockers) then empty
          else "sub_issues[\($i)]: blocked_by must list sub-issue keys or issue numbers" end),
         (if ($s.covers | type) == "array" and all($s.covers[]; type == "string") then empty
          else "sub_issues[\($i)]: covers must be a list of identifiers" end),
         (if $s.feature == null or ($s.feature | kebab) then empty else "sub_issues[\($i)]: feature must be a feature key" end),
         (if ($s.part | part) then empty else "sub_issues[\($i)]: part must be server, client:field or client:web" end)
         end
     else "manifest: sub_issues missing or empty" end),
    (if .features == null then empty
     elif (.features | type) != "array" then "manifest: features must be a list"
     else .features | to_entries[] | .key as $i | .value as $f
       | if ($f | type) != "object" then "features[\($i)]: not an object" else
         ($f | issue("features[\($i)]")),
         (if ($f.key | kebab) then empty else "features[\($i)]: key missing or not kebab-case" end),
         (if ($f.covers | type) == "array" and ($f.covers | length) > 0 and all($f.covers[]; type == "string") then empty
          else "features[\($i)]: covers must list the scenarios it delivers" end),
         (if ($f.clients | type) == "array" and all($f.clients[]; . == "field" or . == "web") and ($f.clients | unique | length) == ($f.clients | length)
          then empty else "features[\($i)]: clients must list field and/or web" end),
         (if ($f.blocked_by // [] | blockers) then empty else "features[\($i)]: blocked_by must list feature keys or issue numbers" end)
         end
     end),
    (if $ext then
       if (.existing | type) != "array" then "manifest: existing must be a list"
       else .existing | to_entries[] | .key as $i | .value as $e
         | if ($e | type) != "object" then "existing[\($i)]: not an object" else
           (if ($e.number | type) == "number" and $e.number == ($e.number | floor) and $e.number > 0 then empty
            else "existing[\($i)]: number must be an issue number" end),
           (if ($e.covers | type) == "array" and all($e.covers[]; type == "string") then empty
            else "existing[\($i)]: covers must be a list of identifiers" end),
           (if $e.feature == null or ($e.feature | kebab) then empty else "existing[\($i)]: feature must be a feature key" end),
           (if ($e.part | part) then empty else "existing[\($i)]: part must be server, client:field or client:web" end),
           (if ($e.blocked_by // [] | blockers) then empty else "existing[\($i)]: blocked_by must list sub-issue keys or issue numbers" end)
           end
       end
     else empty end),
    (if (.deferred // [] | type) == "array"
        and all((.deferred // [])[]; type == "object" and (.id | str) and (.reason | str)
                                     and (.part == null or .part == "client:field" or .part == "client:web"))
     then empty else "manifest: each deferred entry needs an id and a reason, and a part, if any, client:field or client:web" end)
  ' "$m")"
  if [ -n "$shape" ]; then
    while IFS= read -r l; do fail "$l"; done <<< "$shape"
    return 8
  fi
  REPO_LABELS="$(repo_labels)"     # an assignment: a failed read stops check here (exit 2)

  # Titles, keys and the parent title.
  while IFS= read -r l; do fail "$l"; done < <(jq -r '
    ([.parent.title, .sub_issues[].title, (.features // [])[].title] | map(select(. != null)) | group_by(.)[] | select(length > 1) | "title \"\(.[0])\" used twice"),
    ([.sub_issues[].key, (.features // [])[].key] | group_by(.)[] | select(length > 1) | "key \"\(.[0])\" used twice")' "$m")
  title="$(cmd_title "$bp")"
  if $ext; then
    jq -e --slurpfile g "$gr" '.parent.number == $g[0].parent.number' "$m" > /dev/null \
      || fail "parent: number $(jq -r .parent.number "$m") is not the graph's parent #$(jq -r .parent.number "$gr")"
    [ "$(jq -r .parent.title "$gr")" = "$title" ] \
      || fail "graph: parent #$(jq -r .parent.number "$gr") is titled \"$(jq -r .parent.title "$gr")\", expected \"$title\""
    check_issue parent "$dir/$(jq -r .parent.body "$m")" "$title" -
  else
    [ "$(jq -r .parent.title "$m")" = "$title" ] || fail "parent: title must be \"$title\""
    check_issue parent "$dir/$(jq -r .parent.body "$m")" "$(jq -r .parent.title "$m")" "$(jq -c .parent.labels "$m")"
  fi

  # Each issue: headings, sections, BP link, labels.
  nf="$(jq '.features // [] | length' "$m")"
  for ((s = 0; s < nf; s++)); do
    check_issue "feature $(jq -r ".features[$s].key" "$m")" "$dir/$(jq -r ".features[$s].body" "$m")" \
      "$(jq -r ".features[$s].title" "$m")" "$(jq -c ".features[$s].labels" "$m")"
  done
  n="$(jq '.sub_issues | length' "$m")"
  for ((s = 0; s < n; s++)); do
    where="$(jq -r ".sub_issues[$s].key" "$m")"
    check_issue "$where" "$dir/$(jq -r ".sub_issues[$s].body" "$m")" \
      "$(jq -r ".sub_issues[$s].title" "$m")" "$(jq -c ".sub_issues[$s].labels" "$m")"
  done

  # Dependencies: known keys, no self-reference, no cycle. A sub-issue, new or existing, is
  # blocked by new sub-issues (keys) or issues (numbers); a feature by features (keys) or issues
  # outside the BP (numbers), never as a whole by a sub-issue: shared work blocks the sub-issues
  # that need it (issues-convention.md section 4).
  known="$(jq -r --slurpfile gs "$gr" '
    [.sub_issues[].key] as $keys | [(.features // [])[].key] as $fkeys
    | [($gs[0] // {sub_issues: []}).sub_issues[].number] as $gnums
    | (.sub_issues[] | .key as $k | (.blocked_by // [])[] | select(type == "string")
       | if . == $k then "\($k): blocked by itself"
         elif (. as $b | $keys | index($b)) == null then "\($k): blocked by unknown key \"\(.)\""
         else empty end),
      ((.existing // [])[] | "#\(.number)" as $k | (.blocked_by // [])[] | select(type == "string")
       | if (. as $b | $keys | index($b)) == null then "\($k): blocked by unknown key \"\(.)\"" else empty end),
      ((.features // [])[] | .key as $k | (.blocked_by // [])[]
       | if type == "string" then
           if . == $k then "feature \($k): blocked by itself"
           elif (. as $b | $fkeys | index($b)) != null then empty
           elif (. as $b | $keys | index($b)) != null then "feature \($k) is blocked by sub-issue \(.), not a feature"
           else "feature \($k): blocked by unknown key \"\(.)\"" end
         elif (. as $b | $gnums | index($b)) != null then "feature \($k) is blocked by sub-issue #\(.), not a feature"
         else empty end)' "$m")"
  if [ -n "$known" ]; then
    while IFS= read -r l; do fail "$l"; done <<< "$known"
  else
    if ! err="$(order "$m" 2>&1 > /dev/null)"; then
      fail "dependencies: $(sed -n 's/.*cycle among/cycle among/p' <<< "$err" | head -1)"
    fi
    if ! err="$(order "$m" features 2>&1 > /dev/null)"; then
      fail "features: $(sed -n 's/.*cycle among/cycle among/p' <<< "$err" | head -1)"
    fi
  fi

  # Coverage: every scenario, every invariant the contract applies, every contract section.
  bpc="${bp//-/}"
  ids="$( { grep -oE "^\*\*$bpc-AC-[0-9]+" "$DOCS/$REL/acceptance.md" | sed 's/^\*\*//'
            front "$DOCS/$REL/contract.md" applies | grep -oE 'INV-[A-Z]+-[0-9]+' || true
            grep -oE '^## [0-9]+\.' "$DOCS/$REL/contract.md" | sed -E 's/^## ([0-9]+)\./contract.md §\1/'
          } | awk '!seen[$0]++')"
  [ -n "$ids" ] || fail "coverage: no scenario, invariant or contract section found in $REL"
  for ((s = 0; s < n; s++)); do
    where="$(jq -r ".sub_issues[$s].key" "$m")"
    body="$dir/$(jq -r ".sub_issues[$s].body" "$m")"
    while IFS= read -r id; do
      [ -n "$id" ] || continue
      if ! grep -qxF -- "$id" <<< "$ids"; then fail "$where: covers unknown identifier \"$id\""
      elif [ -f "$body" ] && ! names "$body" "$id"; then fail "$where: covers $id but its body does not name it"
      fi
    done < <(jq -r ".sub_issues[$s].covers[]" "$m")
  done
  if $ext; then
    # An existing sub-issue's covers are named in its body as GitHub holds it (graph.json).
    while IFS=$'\t' read -r k id; do
      [ -n "$id" ] || continue
      if ! grep -qxF -- "$id" <<< "$ids"; then fail "#$k: covers unknown identifier \"$id\""
      elif ! names <(jq -r --argjson n "$k" '.sub_issues[] | select(.number == $n) | .body // ""' "$gr") "$id"; then
        fail "#$k covers $id but its body does not name it"
      fi
    done < <(jq -r '.existing[] | .number as $n | .covers[] | "\($n)\t\(.)"' "$m")
  fi
  for ((s = 0; s < nf; s++)); do
    k="$(jq -r ".features[$s].key" "$m")"
    body="$dir/$(jq -r ".features[$s].body" "$m")"
    [ -f "$body" ] || continue
    while IFS= read -r id; do
      if [[ ! "$id" =~ ^$bpc-AC-[0-9]+$ ]] || ! grep -qxF -- "$id" <<< "$ids"; then fail "feature $k: covers \"$id\", not a scenario of $bp"
      elif ! names "$body" "$id"; then fail "feature $k: covers $id but its body does not name it"
      fi
    done < <(jq -r ".features[$s].covers[]" "$m")
    while IFS= read -r x; do
      grep -qwF -- "$x" "$body" || fail "feature $k: lists client $x but its body does not name it"
    done < <(jq -r ".features[$s].clients[]" "$m")
  done
  pbody="$dir/$(jq -r .parent.body "$m")"
  while IFS= read -r id; do
    [ -n "$id" ] || continue
    if ! grep -qxF -- "$id" <<< "$ids"; then fail "deferred: unknown identifier \"$id\""
    elif [ -f "$pbody" ] && ! names <(section "$pbody" "Out of scope") "$id"; then fail "deferred: $id is not stated in the parent's Out of scope"
    fi
  done < <(jq -r '(.deferred // [])[].id' "$m")
  while IFS= read -r id; do
    jq -e --arg id "$id" 'any(.sub_issues[].covers[], (.existing // [])[].covers[]; . == $id)
                          or any((.deferred // [])[] | select(.part == null) | .id; . == $id)' "$m" > /dev/null \
      || fail "coverage: $id is neither covered by a sub-issue nor deferred"
  done <<< "$ids"

  # Features and client parts (issues-convention.md section 4), when the breakdown has features,
  # is an extension, or the contract marks a client part.
  marks="$(client_marks "$DOCS/$REL/contract.md" "$bpc" | jq -Rsc '[split("\n")[] | select(length > 0) | split("\t") | {id: .[0], client: .[1]}]')"
  while IFS= read -r x; do
    fail "contract: unknown client \"$x\" in Client ($x)"
  done < <(jq -r '.[] | select(.client != "field" and .client != "web") | .client' <<< "$marks" | awk '!seen[$0]++')
  active="$(jq -r --argjson ext "$ext" --argjson marks "$marks" '((.features // []) | length) > 0 or $ext or ($marks | length) > 0' "$m")"
  if [ "$active" = true ]; then
    while IFS= read -r l; do fail "$l"; done < <(jq -r \
      --slurpfile gs "$gr" --argjson marks "$marks" --argjson ids "$(jq -Rsc 'split("\n") | map(select(length > 0))' <<< "$ids")" \
      --arg bpc "$bpc" '
      (.features // []) as $features
      | ($gs[0] // {parent: {}, sub_issues: [], features: []}) as $g
      | ([.sub_issues[] | {label: .key, key, number: null, feature, part: (.part // "server"), covers, blocked: (.blocked_by // [])}]
         + [(.existing // [])[] | .number as $n
            | {label: "#\($n)", key: null, number: $n, feature, part: (.part // "server"), covers,
               blocked: ([$g.sub_issues[] | select(.number == $n) | .blocked_by[] | .number] + (.blocked_by // []))}]) as $members
      | def resolve($b): if ($b | type) == "string" then first($members[] | select(.key == $b)) // null
                         else first($members[] | select(.number == $b)) // null end;
        def fkey($k): first($features[] | select(.key == $k)) // null;
        def reaches($from; $to): # does feature $from wait on feature $to, through feature blockers?
          def go($seen):
            ([$seen[], ($seen[] as $s | (fkey($s).blocked_by // [])[] | select(type == "string"))] | unique) as $n
            | if ($n | length) == ($seen | length) then $seen else go($n) end;
          (go([$from]) | index($to)) != null and $from != $to;
        def scen: test("^" + $bpc + "-AC-[0-9]+$");
        [(.deferred // [])[] | select(.part == null) | .id] as $whole
      | [(.deferred // [])[] | select(.part != null) | "\(.id) \(.part)"] as $parts
      # The extension against the graph.
      | (if (.existing | type) == "array" then
           (if ($g.features // [] | length) > 0 then "graph.json holds features already: the breakdown is grouped" else empty end),
           ([.existing[].number] as $listed
            | ($g.sub_issues[] | select(.number as $n | $listed | index($n) == null) | "#\(.number) of the graph is not listed in existing"),
              (.existing[] | .number as $n | select([$g.sub_issues[].number] | index($n) == null) | "existing #\($n) is not a sub-issue of the graph"),
              ($listed | group_by(.)[] | select(length > 1) | "existing #\(.[0]) listed twice")),
           ($g.parent.repository as $r | $g.sub_issues[] | select($r != null and .repository != $r)
            | "existing #\(.number) belongs to \(.repository), not \($r)")
         else empty end),
        # Features: labels and members.
        ($features[] | select(.labels | index("type:story") == null) | "feature \(.key): a feature carries type:story"),
        ($members[] | select(.feature != null and fkey(.feature) == null) | "\(.label): unknown feature \"\(.feature)\""),
        ($members[] | select(.feature == null and (.part | startswith("client:")))
         | "\(.label): a \(.part) sub-issue belongs to no feature"),
        ($members[] | select(.feature != null and fkey(.feature) != null and (.part | startswith("client:"))) | . as $s
         | (.part | sub("^client:"; "")) as $x | select(fkey($s.feature).clients | index($x) == null)
         | "\(.label): part \(.part), but feature \(.feature) does not list client \($x)"),
        ($features[] | .key as $k | select(all($members[]; .feature != $k)) | "feature \($k) has no sub-issue"),
        ($features[] | .key as $k | select(any($members[]; .feature == $k)) | .clients[] as $x
         | select(all($members[]; .feature != $k or .part != "client:\($x)"))
         | "feature \($k) lists client \($x) but has no client:\($x) sub-issue"),
        # Scenarios: each in exactly one feature; a member covers only its feature'"'"'s scenarios.
        ($ids[] | select(scen) | . as $id | select($whole | index($id) == null)
         | [$features[] | select(.covers | index($id) != null) | .key] as $in
         | if ($in | length) == 0 then "\($id) is in no feature'"'"'s covers"
           elif ($in | length) > 1 then "\($id) is in the covers of \($in | length) features: \($in | join(", "))"
           else empty end),
        ($members[] | select(.feature != null and fkey(.feature) != null) | . as $s
         | .covers[] | select(scen) | . as $id | select(fkey($s.feature).covers | index($id) == null)
         | "\($s.label) covers \($id), outside the covers of its feature \($s.feature)"),
        # Client marks: the feature covering a marked scenario lists the client and has a client
        # sub-issue covering it; a marked invariant is covered by a client sub-issue.
        ($marks[] | select(.client == "field" or .client == "web") | . as $mk
         | select($whole | index($mk.id) == null) | select($parts | index("\($mk.id) client:\($mk.client)") == null)
         | if ($mk.id | scen) then
             (first($features[] | select(.covers | index($mk.id) != null)) // null) as $f
             | if $f == null then empty
               else
                 (if $f.clients | index($mk.client) == null
                  then "feature \($f.key) covers \($mk.id), whose proof names Client (\($mk.client)), but does not list client \($mk.client)"
                  else empty end),
                 (if any($members[]; .feature == $f.key and .part == "client:\($mk.client)" and (.covers | index($mk.id) != null)) then empty
                  else "\($mk.id): its Client (\($mk.client)) part is covered by no client:\($mk.client) sub-issue of feature \($f.key)" end)
               end
           elif any($members[]; .part == "client:\($mk.client)" and (.covers | index($mk.id) != null)) then empty
           else "\($mk.id): its Client (\($mk.client)) part is covered by no client:\($mk.client) sub-issue" end),
        # In an extension, no cycle through new and existing sub-issues (order sees new ones only).
        (if (.existing | type) == "array" then
           def nexts($l): [first($members[] | select(.label == $l)) | .blocked[] | resolve(.) | select(. != null) | .label];
           def closure($set): ([$set[], ($set[] | nexts(.)[])] | unique) as $n
             | if ($n | length) == ($set | length) then $set else closure($n) end;
           ([$members[] | .label as $l | select(closure(nexts($l)) | index($l) != null) | $l] | sort) as $cyc
           | if ($cyc | length) > 0 then "dependencies: cycle among: \($cyc | join(", "))" else empty end
         else empty end),
        # A sub-issue waiting on another feature'"'"'s sub-issue: its feature waits on that feature.
        ($members[] | select(.feature != null) | . as $s | .blocked[] | resolve(.) as $t
         | select($t != null and $t.feature != null and $t.feature != $s.feature)
         | select(reaches($s.feature; $t.feature) | not)
         | "\($s.label) is blocked by \($t.label) of feature \($t.feature), but feature \($s.feature) is not blocked by feature \($t.feature)")
      ' "$m")
  fi

  if [ "$FAILS" -gt 0 ]; then
    echo "check: $FAILS item(s) failed for $bp ($REL)"
    return 8
  fi
  if $ext; then
    echo "check: clean, $bp ($REL): extension of #$(jq -r .parent.number "$m"): $(jq '.existing | length' "$m") existing sub-issue(s), $nf feature(s), $n new sub-issue(s); $(grep -c . <<< "$ids") identifier(s) covered or deferred; feature order: $(order "$m" features | paste -sd' ' -); creation order: $(order "$m" | paste -sd' ' -)"
  elif [ "$nf" -gt 0 ]; then
    echo "check: clean, $bp ($REL): parent, $nf feature(s) and $n sub-issue(s); $(grep -c . <<< "$ids") identifier(s) covered or deferred; feature order: $(order "$m" features | paste -sd' ' -); creation order: $(order "$m" | paste -sd' ' -)"
  else
    echo "check: clean, $bp ($REL): parent and $n sub-issue(s); $(grep -c . <<< "$ids") identifier(s) covered or deferred; creation order: $(order "$m" | paste -sd' ' -)"
  fi
}

# The digest of a breakdown: every file of <dir> by relative name and content, except the files
# this script writes there. A review output carries it (SKILL.md, step 7); create compares it.
WRITTEN="check.log created.json created-graph.json live-graph.json"
digest_of() {
  local dir="$1" f d
  d="$(cd "$dir" && find . -type f -print0 | sort -z | while IFS= read -r -d '' f; do
         case " $WRITTEN " in *" ${f#./} "*) continue ;; esac
         printf '%s  %s\n' "$(sha256sum < "$f" | cut -d' ' -f1)" "${f#./}"
       done | sha256sum | cut -d' ' -f1)"
  printf '%s\n' "$d"
}
cmd_digest() {
  outside_repo "$1"
  [ -d "$1" ] || die 2 "no such breakdown directory: $(basename "$1")"
  printf 'breakdown digest: %s\n' "$(digest_of "$1")"
}

# ---------------------------------------------------------------------------------------
# GitHub reads
# ---------------------------------------------------------------------------------------

# The number of the issue titled exactly <title>, in any state, or nothing. Read from the
# issues list, not the search index, so that an issue created a moment ago is found.
find_parent() {
  local list n
  list="$(gh issue list --state all --limit "$LIST_LIMIT" --json number,title)" || die 2 "could not list the issues"
  [ "$(jq length <<< "$list")" -lt "$LIST_LIMIT" ] \
    || die 2 "the issue listing reached its limit of $LIST_LIMIT; the parent cannot be found reliably, STOP"
  n="$(jq --arg t "$1" '[.[] | select(.title == $t)] | length' <<< "$list")"
  [ "$n" -le 1 ] || die 2 "$n issues are titled \"$1\"; STOP"
  jq -r --arg t "$1" '.[] | select(.title == $t) | .number' <<< "$list"
}

pages() { # endpoint -> one array, every page merged
  gh api --paginate --slurp "$1" | jq -c 'add // []'
}

# An issue as the graph keeps it: its id (the REST sub-issue calls take it), repository, body,
# labels by name, and its count of sub-issues (null when GitHub does not report it).
ISSUE='{id, number, title, state, body: (.body // null),
        repository: (if .repository_url then (.repository_url | sub("^.*/repos/"; "")) else null end),
        labels: (.labels | map(if type == "object" then .name else . end)), total: (.sub_issues_summary.total // null)}'

blockers_of() { # repository issue-number -> its blockers, every page
  pages "repos/$1/issues/$2/dependencies/blocked_by?per_page=100" \
    | jq -c 'map({repository: (.repository_url | sub("^.*/repos/"; "")), number, state})'
}

# The parent, its features and every sub-issue with its blockers. A direct sub-issue of the
# parent that has sub-issues is a feature (issues-convention.md section 4): it carries
# type:story, and its own sub-issues have none. Issues pass through files, never as command
# arguments: their bodies together exceed what one argument holds.
cmd_graph() {
  local bp="$1" out="$2" p="${3:-}" title line kid n rp total blk tmp f
  outside_repo "$out"
  cd "$REPO"
  title="$(cmd_title "$bp")"
  if [ -z "$p" ]; then
    p="$(find_parent "$title")"
    if [ -z "$p" ]; then
      echo '{"parent":null}' > "$out"
      echo "graph: no issue titled \"$title\" (parent null)"
      return 0
    fi
  fi
  [[ "$p" =~ ^[0-9]+$ ]] || die 2 "not an issue number: $p"
  GRAPH_TMP="$(mktemp -d)"; tmp="$GRAPH_TMP"; trap 'rm -rf "${GRAPH_TMP:-}"' EXIT
  gh api "repos/{owner}/{repo}/issues/$p" > "$tmp/parent.raw" || die 2 "could not read issue #$p"
  jq -c '{number, state, title, body: (.body // null),
          repository: (if .repository_url then (.repository_url | sub("^.*/repos/"; "")) else null end)}' "$tmp/parent.raw" > "$tmp/parent.json"
  pages "repos/{owner}/{repo}/issues/$p/sub_issues?per_page=100" > "$tmp/direct.raw" || die 2 "could not list the sub-issues of #$p"
  jq -c ".[] | $ISSUE" "$tmp/direct.raw" > "$tmp/direct.jsonl"
  : > "$tmp/members.jsonl"; : > "$tmp/features.jsonl"
  while IFS= read -r line; do
    n="$(jq -r .number <<< "$line")"; rp="$(jq -r '.repository // "{owner}/{repo}"' <<< "$line")"
    total="$(jq -r .total <<< "$line")"
    : > "$tmp/kids.jsonl"
    if [ "$total" = null ] || [ "$total" -gt 0 ]; then
      pages "repos/$rp/issues/$n/sub_issues?per_page=100" > "$tmp/kids.raw" || die 2 "could not list the sub-issues of #$n"
      jq -c ".[] | $ISSUE" "$tmp/kids.raw" > "$tmp/kids.jsonl"
    fi
    if [ ! -s "$tmp/kids.jsonl" ]; then
      jq -c '. + {feature: null}' <<< "$line" >> "$tmp/members.jsonl"
      continue
    fi
    jq -e '.labels | index("type:story") != null' <<< "$line" > /dev/null \
      || die 2 "#$n has sub-issues but is not a feature (type:story); STOP"
    while IFS= read -r kid; do
      total="$(jq -r .total <<< "$kid")"
      if [ "$total" = null ]; then
        total="$(pages "repos/$(jq -r '.repository // "{owner}/{repo}"' <<< "$kid")/issues/$(jq -r .number <<< "$kid")/sub_issues?per_page=100" | jq length)" \
          || die 2 "could not list the sub-issues of #$(jq -r .number <<< "$kid")"
      fi
      [ "$total" -eq 0 ] || die 2 "#$(jq -r .number <<< "$kid"), a sub-issue of feature #$n, has sub-issues: nesting deeper than a feature; STOP"
      jq -c --argjson f "$n" '. + {feature: $f}' <<< "$kid" >> "$tmp/members.jsonl"
    done < "$tmp/kids.jsonl"
    jq -c '{number, title, state, labels, repository}' <<< "$line" >> "$tmp/features.jsonl"
  done < "$tmp/direct.jsonl"
  # Each feature's and each sub-issue's blockers, read from the issue's own repository.
  for f in features members; do
    : > "$tmp/$f.out"
    while IFS= read -r line; do
      blk="$(blockers_of "$(jq -r '.repository // "{owner}/{repo}"' <<< "$line")" "$(jq -r .number <<< "$line")")" \
        || die 2 "could not list the blockers of #$(jq -r .number <<< "$line")"
      jq -c --argjson b "$blk" '. + {blocked_by: $b} | del(.total)' <<< "$line" >> "$tmp/$f.out"
    done < "$tmp/$f.jsonl"
  done
  jq -n --slurpfile parent "$tmp/parent.json" --slurpfile feats "$tmp/features.out" --slurpfile subs "$tmp/members.out" \
    '{parent: $parent[0], features: [$feats[] | del(.repository)], sub_issues: $subs}' > "$out"
  echo "graph: parent #$p ($(jq -r .state "$tmp/parent.json")), $(jq -s length "$tmp/features.out") feature(s), $(jq -s length "$tmp/members.out") sub-issue(s)"
}

# ---------------------------------------------------------------------------------------
# next: the selection rule. Reads the graph file only.
# ---------------------------------------------------------------------------------------

cmd_next() {
  local g="$1" out
  [ -f "$g" ] || die 2 "no such graph: $(basename "$g")"
  jq -e '(.parent == null) or ((.parent.number | type) == "number" and (.sub_issues | type) == "array"
         and all(.sub_issues[]; (.number | type) == "number" and (.state | type) == "string"
                 and (.labels | type) == "array" and (.blocked_by | type) == "array"))' "$g" > /dev/null 2>&1 \
    || die 2 "not a graph written by deliver.sh graph: $(basename "$g")"
  # The feature in progress (issues-convention.md section 4): among the open features whose
  # blockers are closed and which hold an open sub-issue, a started one (a sub-issue closed)
  # first, otherwise the first, each by priority then number. Then (a) its open unblocked
  # sub-issues; (b) otherwise the open unblocked shared sub-issues among the transitive open
  # blockers of its open sub-issues; (c) otherwise every open unblocked sub-issue. Another
  # feature's sub-issue is never named by (a) or (b). A graph without features is (c) alone.
  out="$(jq -r '
    {"prio:critical": 0, "prio:high": 1, "prio:normal": 2, "prio:low": 3} as $rank
    | def prios: [.labels[] | select(startswith("prio:"))];
      def r: (prios | if length == 1 then ($rank[.[0]] // 9) else 9 end);
      def same($b): .number == $b.number and (.repository == null or .repository == $b.repository);
    if .parent == null then "stop: no parent issue for this BP; the breakdown has not been created"
    elif (.sub_issues | length) == 0 then
      "stop: parent #\(.parent.number) has no sub-issue; the breakdown is incomplete, for the maintainer"
    else
      .parent.number as $p
      | [.sub_issues[] | .feature = (.feature // null)] as $subs
      | [$subs[] | select(.state == "open")] as $open
      | [$open[] | select(all(.blocked_by[]; .state == "closed"))] as $cand
      | [(.features // [])[] | select(.state == "open")] as $features
      | [$features[] | . as $f | select(all((.blocked_by // [])[]; .state == "closed"))
                     | select(any($open[]; .feature == $f.number))] as $ready
      | ([$ready[] | . as $f | select(any($subs[]; .feature == $f.number and .state == "closed"))] | sort_by([r, .number]))
        as $started
      | (if ($started | length) > 0 then $started[0] elif ($ready | length) > 0 then ($ready | sort_by([r, .number]))[0]
         else null end) as $F
      | (if $F == null then [] else [$cand[] | select(.feature == $F.number)] end) as $a
      | (if $F == null or ($a | length) > 0 then []
         else
           # Every open sub-issue of the graph reached from the feature'"'"'s open sub-issues
           # through open blockers, whatever its feature.
           [$open[] | select(.feature == $F.number)] as $seed
           | def grow($set):
               ([$set[], ($set[] | .blocked_by[] | select(.state != "closed") as $b | $open[] | select(same($b)))]
                | unique_by([.repository, .number])) as $next
               | if ($next | length) == ($set | length) then $set else grow($next) end;
             grow($seed) as $reach
           | [$cand[] | select(.feature == null) | . as $c | select(any($reach[]; .number == $c.number and .repository == $c.repository))]
         end) as $b
      # A feature blocked by an open feature holds back its sub-issues, in (c) too.
      | [$features[] | select(any((.blocked_by // [])[]; .state != "closed")) | .number] as $held
      | (if ($a | length) > 0 then $a elif ($b | length) > 0 then $b
         else [$cand[] | . as $c | select($c.feature == null or ($held | index($c.feature)) == null)] end) as $set
      | [$set[] | select((prios | length) != 1 or $rank[prios[0]] == null)] as $bad
      | [$features[] | . as $f | select(any($subs[]; .feature == $f.number) and all($subs[] | select(.feature == $f.number); .state == "closed"))
         | "  feature #\(.number): every sub-issue is closed; it is closed once usable on staging through each surface it touches (issues-convention.md section 7), by the maintainer"] as $waiting
      | if ($open | length) == 0 then "next: none, every sub-issue of #\($p) is closed", $waiting[]
        elif ($bad | length) > 0 then
          "stop: open unblocked sub-issue(s) without exactly one prio:critical|high|normal|low label: "
          + ([$bad[] | "#\(.number) (\(prios | join(", ") | if . == "" then "none" else . end))"] | join(", "))
        elif ($set | length) == 0 then
          "next: none, no open sub-issue of #\($p) is unblocked",
          ($open | sort_by(.number)[]
           | "  #\(.number) blocked by " + ([.blocked_by[] | select(.state != "closed") | "\(.repository)#\(.number)"] | join(", "))),
          $waiting[]
        else
          "next: /agent-delivery:fix-issue \($set | sort_by([$rank[prios[0]], .number]) | .[0].number)", $waiting[]
        end
    end' "$g")"
  printf '%s\n' "$out"
  case "$out" in stop:*) return 8 ;; esac
}

# What a run does, read from the graph file only: derive the breakdown (no parent), extend it
# (an open parent with no feature: its sub-issues are regrouped by feature and the missing
# client sub-issues derived), or name the next sub-issue.
cmd_mode() {
  local g="$1"
  [ -f "$g" ] || die 2 "no such graph: $(basename "$g")"
  jq -e '(.parent == null) or ((.parent.number | type) == "number" and (.sub_issues | type) == "array")' "$g" > /dev/null 2>&1 \
    || die 2 "not a graph written by deliver.sh graph: $(basename "$g")"
  jq -r 'if .parent == null then "mode: derive"
         elif .parent.state == "open" and ((.features // []) | length) == 0 then "mode: extend"
         else "mode: next" end' "$g"
}

# ---------------------------------------------------------------------------------------
# create
# ---------------------------------------------------------------------------------------

CREATED=""; PARENT_NO=""
partial() {
  echo "create: STOPPED, $1"
  echo "create: created so far (created.json):"; jq . "$CREATED"
  if [ -n "$PARENT_NO" ]; then
    echo "create: sub-issues GitHub lists under #$PARENT_NO, by title:"
    pages "repos/{owner}/{repo}/issues/$PARENT_NO/sub_issues?per_page=100" | jq -r '.[] | "  #\(.number) \(.title)"' \
      || echo "  (could not be listed)"
  fi
  local f
  for f in $(jq -r '(.features // {})[]' "$CREATED" 2> /dev/null); do
    echo "create: sub-issues GitHub lists under feature #$f, by title:"
    pages "repos/{owner}/{repo}/issues/$f/sub_issues?per_page=100" | jq -r '.[] | "  #\(.number) \(.title)"' \
      || echo "  (could not be listed)"
  done
  echo "create: the maintainer finishes or removes this partial creation before the next run"
  exit 9
}

record() { # jq-update key number -> created.json
  jq --arg k "$2" --argjson n "$3" "$1" "$CREATED" > "$CREATED.tmp" && mv "$CREATED.tmp" "$CREATED"
}

issue_no() { # gh issue create output -> number
  local url
  url="$(tail -1 <<< "$1")"
  [[ "$url" =~ /issues/([0-9]+)$ ]] && printf '%s\n' "${BASH_REMATCH[1]}"
}

# Does review output <file> carry the breakdown digest <d>, and no other? A reviewer copies the
# line "breakdown digest: <d>" of its input into its summary (SKILL.md, step 7).
carries() { # file digest -> 0 yes, 1 none, 2 another
  jq -e --arg d "$2" '[.summary // "" | scan("breakdown digest: ([0-9a-f]+)")[]] as $ds
                      | if ($ds | length) == 0 then error("none") else all($ds[]; . == $d) end' "$1" > /dev/null 2>&1 && return 0
  jq -e '(.summary // "") | test("breakdown digest: [0-9a-f]+")' "$1" > /dev/null 2>&1 && return 2
  return 1
}

# Does decision file <file> hold the line <head>, exactly, followed by a "decision: <text>" line?
decided() { # head file
  HEAD="$1" awk '$0 == ENVIRON["HEAD"] { if ((getline nx) > 0 && nx ~ /^decision: [^[:space:]]/) ok = 1 } END { exit !ok }' "$2"
}

# The agreement create needs before any write, as one JSON record on stdout; exit 2 otherwise.
#   --agreed  <claude.json> <codex.json>                both reviewers approve this exact breakdown:
#     each output approves, keeps no blocking finding, and carries the current digest only.
#   --decided <decision.md> <claude.json> <codex.json>  the maintainer's decision at the review cap
#     (ADR-ORG-010 §5), recorded as the maintainer's, never as an approval. The decision
#     file carries "breakdown digest: <d>" of the breakdown now; the maintainer's message under
#     "## Maintainer's message"; "finding: <title>" then "decision: <text>" for every blocking
#     finding of the outputs; "invalid output: <file>" then "decision: <text>" for an output that
#     is not a review output; and, when the decision changed the breakdown after the last cycle,
#     "reviewed digest: <r>", the digest the outputs carry.
agreement() { # dir mode files...
  local dir="$1" kind="$2" d f t dec="" rc r="" valid=() names=()
  shift 2
  d="$(digest_of "$dir")"
  if [ "$kind" = --decided ]; then dec="$1"; shift; fi
  for f in "$@" ${dec:+"$dec"}; do
    outside_repo "$f"
    [ -f "$f" ] || die 2 "refused, no such file: $(basename "$f"); nothing created"
  done
  for f in "$@"; do
    if ! jq -e 'type == "object" and (.verdict | type) == "string" and (.blocking_findings | type) == "array"' "$f" > /dev/null 2>&1; then
      [ "$kind" = --decided ] && decided "invalid output: $(basename "$f")" "$dec" \
        || die 2 "refused, $(basename "$f") is not a review output; nothing created, stop for the maintainer"
      continue
    fi
    valid+=("$f")
    if [ "$kind" = --agreed ]; then
      rc=0; carries "$f" "$d" || rc=$?
      [ "$rc" -ne 1 ] || die 2 "refused, $(basename "$f") carries no breakdown digest; nothing created, stop for the maintainer"
      [ "$rc" -ne 2 ] || die 2 "refused, $(basename "$f") answers another breakdown (its digest is not the current one); nothing created"
      jq -e '.verdict == "approve" and (.blocking_findings | length) == 0' "$f" > /dev/null \
        || die 2 "refused, $(basename "$f") does not approve: its blocking findings go to the maintainer; nothing created"
    else
      t="$(jq -r '[.summary // "" | scan("breakdown digest: ([0-9a-f]+)")[]] | unique | if length == 1 then .[0] else "" end' "$f")"
      [ -n "$t" ] || die 2 "refused, $(basename "$f") carries no breakdown digest, or several; nothing created, stop for the maintainer"
      [ -z "$r" ] || [ "$r" = "$t" ] || die 2 "refused, the review outputs answer different breakdowns; nothing created"
      r="$t"
    fi
  done
  if [ "$kind" = --decided ]; then
    grep -qxF -- "breakdown digest: $d" "$dec" \
      || die 2 "refused, $(basename "$dec") does not carry the current breakdown digest; nothing created"
    [ -z "$r" ] || [ "$r" = "$d" ] || grep -qxF -- "reviewed digest: $r" "$dec" \
      || die 2 "refused, the breakdown changed since the last cycle and $(basename "$dec") does not name the reviewed digest $r; nothing created"
    # The message: the text under its heading, before the first structured line.
    awk '/^(finding|invalid output|decision|reviewed digest|breakdown digest): / { if (m) exit }
         /^## Maintainer.s message$/ { m = 1; next } m && /[^[:space:]]/ { found = 1 } END { exit !found }' "$dec" \
      || die 2 "refused, $(basename "$dec") holds no maintainer's message; nothing created"
    if [ "${#valid[@]}" -gt 0 ]; then
      while IFS= read -r t; do
        decided "finding: $t" "$dec" \
          || die 2 "refused, $(basename "$dec") has no decision for the blocking finding \"$t\"; nothing created"
      done < <(jq -r '.blocking_findings[].title' "${valid[@]}")
    fi
    for f in "$@"; do names+=("$(basename "$f")"); done
    jq -nc --arg d "$d" --arg r "${r:-$d}" --arg dec "$(basename "$dec")" --args \
      '{by: "maintainer", digest: $d, reviewed: $r, decision: $dec, outputs: $ARGS.positional}' "${names[@]}"
  else
    for f in "$@"; do names+=("$(basename "$f")"); done
    jq -nc --arg d "$d" --args '{by: "reviewers", digest: $d, outputs: $ARGS.positional}' "${names[@]}"
  fi
}

# The fields GitHub must still hold as graph.json read them before an extension writes: the
# parent's body, and each sub-issue's state, body, feature and blockers (N13: no edit is lost).
graph_state() {
  jq -S '{parent: (.parent | {number, body}), features: (.features // []),
          sub_issues: [.sub_issues[] | {number, state, body, feature, blocked_by: (.blocked_by | map("\(.repository)#\(.number)") | sort)}] | sort_by(.number)}' "$1"
}

cmd_create() {
  local dir m bp title existing known used l n k t body args out num blockers repo ext=false agree=null gate="" f
  dir="$(realpath -m -- "$1")"; bp="$2"; m="$dir/manifest.json"
  shift 2
  outside_repo "$dir"
  case "${1:-}" in
    "") ;;
    --agreed)  [ $# -eq 3 ] || die 2 "usage: create <dir> BP-XXX [--agreed <claude.json> <codex.json> | --decided <decision.md> <claude.json> <codex.json>]"; gate="$1" ;;
    --decided) [ $# -eq 4 ] || die 2 "usage: create <dir> BP-XXX [--agreed <claude.json> <codex.json> | --decided <decision.md> <claude.json> <codex.json>]"; gate="$1" ;;
    *) die 2 "usage: create <dir> BP-XXX [--agreed <claude.json> <codex.json> | --decided <decision.md> <claude.json> <codex.json>]" ;;
  esac
  [ -f "$m" ] || die 2 "no manifest.json in the breakdown directory"
  jq -e 'has("existing")' "$m" > /dev/null 2>&1 && ext=true
  if [ -n "$gate" ]; then
    shift
    agree="$(agreement "$dir" "$gate" "$@")"     # an assignment: a refusal stops the run here
  elif $ext; then
    die 2 "refused, an extension is created only on agreement: --agreed <claude.json> <codex.json>, or --decided <decision.md> <claude.json> <codex.json> at the review cap; nothing created"
  fi
  if ! (cmd_check "$dir" "$bp") > "$dir/check.log" 2>&1; then
    cat "$dir/check.log"; die 2 "refused, the breakdown fails check; nothing created"
  fi
  cd "$REPO"
  if $ext; then
    PARENT_NO="$(jq -r .parent.number "$m")"
    (cmd_graph "$bp" "$dir/live-graph.json" "$PARENT_NO") > /dev/null 2>&1 \
      || die 2 "refused, the parent #$PARENT_NO and its sub-issues could not be read again; nothing created"
    [ "$(graph_state "$dir/graph.json")" = "$(graph_state "$dir/live-graph.json")" ] \
      || die 2 "refused, GitHub changed since graph.json was read (a body, a state, a parent or a blocker): nothing created; run the skill again from step 2"
    # The REST move takes the issue's id, read from GitHub now, not from graph.json.
    for n in $(jq -r '.existing[] | select(.feature != null) | .number' "$m"); do
      jq -e --argjson n "$n" 'any(.sub_issues[]; .number == $n and (.id | type) == "number")' "$dir/live-graph.json" > /dev/null \
        || die 2 "refused, GitHub gave no id for #$n, which is to be moved; nothing created"
    done
    PARENT_NO=""
  else
    title="$(jq -r .parent.title "$m")"
    existing="$(find_parent "$title")"     # an assignment: a failed lookup stops the run here
    [ -z "$existing" ] || die 2 "refused, an issue titled \"$title\" already exists (#$existing); nothing created"
  fi
  known="$(gh label list --limit "$LIST_LIMIT" --json name | jq -r '.[].name')" || die 2 "could not list the labels"
  used="$(jq -r '[(.parent.labels // [])[], (.features // [])[].labels[], .sub_issues[].labels[]] | unique[]' "$m")"
  while IFS= read -r l; do
    [ -n "$l" ] || continue
    grep -qxF -- "$l" <<< "$known" || die 2 "refused, label \"$l\" does not exist in the repository; nothing created"
  done <<< "$used"
  for n in $(jq -r '[(.sub_issues[], (.features // [])[], (.existing // [])[]) | .blocked_by // [] | .[] | select(type == "number")] | unique[]' "$m"); do
    gh issue view "$n" --json number > /dev/null 2>&1 \
      || die 2 "refused, blocker #$n is not an issue of this repository; nothing created"
  done
  repo="$(gh repo view --json nameWithOwner -q .nameWithOwner)" || die 2 "could not read the repository name"

  CREATED="$dir/created.json"
  jq -n --argjson ext "$ext" --argjson feats "$(jq '(.features // []) | length > 0' "$m")" --argjson agree "$agree" '
    {parent: null}
    + (if $ext then {body_replaced: false} else {} end)
    + (if $feats then {features: {}} else {} end)
    + (if $ext then {moved: {}} else {} end)
    + {sub_issues: {}}
    + (if $ext then {added_blockers: {}} else {} end)
    + (if $agree != null then {agreement: $agree} else {} end)' > "$CREATED"

  # The parent: created, or, in an extension, its body replaced.
  if $ext; then
    PARENT_NO="$(jq -r .parent.number "$m")"
    record '.parent = $n' "" "$PARENT_NO"
    gh issue edit "$PARENT_NO" --body-file "$dir/$(jq -r .parent.body "$m")" > /dev/null \
      || partial "the body of the parent #$PARENT_NO could not be replaced"
    record '.body_replaced = true' "" 0
    echo "create: parent #$PARENT_NO, body replaced"
  else
    title="$(jq -r .parent.title "$m")"
    args=(--title "$title" --body-file "$dir/$(jq -r .parent.body "$m")")
    while IFS= read -r l; do args+=(--label "$l"); done < <(jq -r '.parent.labels[]' "$m")
    if ! out="$(gh issue create "${args[@]}")"; then
      num="$(issue_no "$out")" && { PARENT_NO="$num"; record '.parent = $n' "" "$num"; }
      partial "the parent could not be created${num:+ as planned (gh failed after creating #$num)}"
    fi
    num="$(issue_no "$out")" || partial "no issue number in gh's answer for the parent: $out"
    PARENT_NO="$num"
    record '.parent = $n' "" "$num"
    echo "create: parent #$num $title"
  fi

  # The features, under the parent, in their dependency order.
  for k in $(order "$m" features); do
    t="$(jq -r --arg k "$k" '.features[] | select(.key == $k) | .title' "$m")"
    body="$(jq -r --arg k "$k" '.features[] | select(.key == $k) | .body' "$m")"
    args=(--title "$t" --body-file "$dir/$body" --parent "$PARENT_NO")
    while IFS= read -r l; do args+=(--label "$l"); done < <(jq -r --arg k "$k" '.features[] | select(.key == $k) | .labels[]' "$m")
    blockers="$(jq -r --arg k "$k" --slurpfile c "$CREATED" '
      .features[] | select(.key == $k) | [(.blocked_by // [])[] | if type == "string" then $c[0].features[.] else . end]
      | map(tostring) | join(",")' "$m")"
    [ -z "$blockers" ] || args+=(--blocked-by "$blockers")
    if ! out="$(gh issue create "${args[@]}")"; then
      num="$(issue_no "$out")" && record '.features[$k] = $n' "$k" "$num"
      partial "feature \"$k\" could not be created${num:+ as planned (gh failed after creating #$num)}"
    fi
    num="$(issue_no "$out")" || partial "no issue number in gh's answer for feature \"$k\": $out"
    record '.features[$k] = $n' "$k" "$num"
    echo "create: #$num feature $k: $t${blockers:+ (blocked by $blockers)}"
  done

  # An extension moves each existing sub-issue assigned to a feature under it. The REST call takes
  # the issue's id, not its number, and replace_parent replaces its current parent.
  if $ext; then
    while IFS=$'\t' read -r n k; do
      [ -n "$n" ] || continue
      f="$(jq -r --arg k "$k" '.features[$k]' "$CREATED")"
      t="$(jq -r --argjson n "$n" '.sub_issues[] | select(.number == $n) | .id' "$dir/live-graph.json")"
      gh api -X POST -F "sub_issue_id=$t" -F replace_parent=true "repos/{owner}/{repo}/issues/$f/sub_issues" > /dev/null \
        || partial "#$n could not be moved under feature #$f"
      record '.moved[$k] = $n' "$n" "$f"
      echo "create: #$n moved under feature #$f ($k)"
    done < <(jq -r '.existing[] | select(.feature != null) | "\(.number)\t\(.feature)"' "$m")
  fi

  # The new sub-issues, under their feature or the parent.
  for k in $(order "$m"); do
    t="$(jq -r --arg k "$k" '.sub_issues[] | select(.key == $k) | .title' "$m")"
    body="$(jq -r --arg k "$k" '.sub_issues[] | select(.key == $k) | .body' "$m")"
    f="$(jq -r --arg k "$k" --slurpfile c "$CREATED" '.sub_issues[] | select(.key == $k) | if .feature then $c[0].features[.feature] else "" end' "$m")"
    args=(--title "$t" --body-file "$dir/$body" --parent "${f:-$PARENT_NO}")
    while IFS= read -r l; do args+=(--label "$l"); done < <(jq -r --arg k "$k" '.sub_issues[] | select(.key == $k) | .labels[]' "$m")
    blockers="$(jq -r --arg k "$k" --slurpfile c "$CREATED" '
      .sub_issues[] | select(.key == $k) | [(.blocked_by // [])[] | if type == "string" then $c[0].sub_issues[.] else . end]
      | map(tostring) | join(",")' "$m")"
    [ -z "$blockers" ] || args+=(--blocked-by "$blockers")
    if ! out="$(gh issue create "${args[@]}")"; then
      num="$(issue_no "$out")" && record '.sub_issues[$k] = $n' "$k" "$num"
      partial "sub-issue \"$k\" could not be created${num:+ as planned (gh failed after creating #$num)}"
    fi
    num="$(issue_no "$out")" || partial "no issue number in gh's answer for \"$k\": $out"
    record '.sub_issues[$k] = $n' "$k" "$num"
    echo "create: #$num $k: $t${blockers:+ (blocked by $blockers)}"
  done

  # An extension adds the planned blockers of existing sub-issues; it never edits their bodies.
  if $ext; then
    while IFS= read -r n; do
      [ -n "$n" ] || continue
      blockers="$(jq -r --argjson n "$n" --slurpfile c "$CREATED" '
        .existing[] | select(.number == $n) | [.blocked_by[] | if type == "string" then $c[0].sub_issues[.] else . end]
        | map(tostring) | join(",")' "$m")"
      gh issue edit "$n" --add-blocked-by "$blockers" > /dev/null || partial "the blockers of #$n could not be added"
      jq --arg k "$n" --arg b "$blockers" '.added_blockers[$k] = ($b | split(",") | map(tonumber))' "$CREATED" > "$CREATED.tmp" \
        && mv "$CREATED.tmp" "$CREATED"
      echo "create: #$n blocked by $blockers, added"
    done < <(jq -r '.existing[] | select((.blocked_by // []) | length > 0) | .number' "$m")
  fi

  # What GitHub now holds, compared with the manifest: the features under the parent with their
  # planned blockers, every sub-issue under its planned feature or the parent with exactly its
  # planned blockers (an existing one: its former blockers and the added ones).
  (cmd_graph "$bp" "$dir/created-graph.json" "$PARENT_NO") > /dev/null 2>&1 \
    || partial "the created issues could not be read back from GitHub"
  out="$(jq -r --arg repo "$repo" --slurpfile c "$CREATED" --slurpfile g "$dir/created-graph.json" \
            --slurpfile g0 "$( $ext && echo "$dir/graph.json" || echo /dev/null)" '
    $c[0] as $c | $g[0] as $g | ($g0[0] // {sub_issues: []}) as $g0
    | ($c.sub_issues) as $nums | ($c.features // {}) as $fnums
    | def where($f): if $f == null then "the parent" else "feature #\($f)" end;
      def full: map("\($repo)#\(.)") | sort;
      def show: join(", ") | if . == "" then "nothing" else . end;
    [ (.sub_issues[] | {label: .key, number: $nums[.key], feature: (if .feature then $fnums[.feature] else null end),
                        want: ([(.blocked_by // [])[] | if type == "string" then $nums[.] else . end] | full)}),
      ((.existing // [])[] | .number as $n | {label: null, number: $n, feature: (if .feature then $fnums[.feature] else null end),
                        want: (([$g0.sub_issues[] | select(.number == $n) | .blocked_by[] | "\(.repository)#\(.number)"])
                               + ([(.blocked_by // [])[] | if type == "string" then $nums[.] else . end] | full) | unique | sort)}) ] as $plan
    | ((.features // [])[] | .key as $k | $fnums[$k] as $n | (first($g.features[] | select(.number == $n)) // null) as $got
       | ([(.blocked_by // [])[] | if type == "string" then $fnums[.] else . end] | full) as $want
       | if $got == null then "#\($n) feature \($k): not listed under the parent as a feature"
         else ([$got.blocked_by[] | "\(.repository)#\(.number)"] | sort) as $have
              | if $want == $have then empty else "#\($n) feature \($k): blocked by \($have | show), planned \($want | show)" end end),
      ($plan[] | . as $p | (first($g.sub_issues[] | select(.number == $p.number)) // null) as $got
       | (if $p.label then "#\($p.number) \($p.label)" else "#\($p.number)" end) as $name
       | if $got == null then "\($name): not listed under the parent"
         else
           (if $got.feature == $p.feature then empty else "\($name): under \(where($got.feature)), planned \(where($p.feature))" end),
           (([$got.blocked_by[] | "\(.repository)#\(.number)"] | sort) as $have
            | if $p.want == $have then empty else "\($name): blocked by \($have | show), planned \($p.want | show)" end)
         end),
      ($g.sub_issues[] | .number as $x | select(([$plan[].number] | index($x)) == null) | "#\(.number): under the parent but not in the manifest"),
      ($g.features[] | .number as $x | select(([$fnums[]] | index($x)) == null) | "#\(.number): a feature under the parent but not in the manifest")' "$m")"
  [ -z "$out" ] || partial "GitHub does not hold the breakdown as planned:
$out"
  echo "create: verified, GitHub holds the parent #$PARENT_NO, its $(jq '.features // [] | length' "$m") feature(s) and $(jq '[.sub_issues[], (.existing // [])[]] | length' "$m") sub-issue(s) with their planned blockers"
}

case "${1:-}" in
  title)  [ $# -eq 2 ] || die 2 "usage: title BP-XXX";                       cmd_title "$2" ;;
  check)  [ $# -eq 3 ] || die 2 "usage: check <dir> BP-XXX";                 cmd_check "$(realpath -m -- "$2")" "$3" ;;
  create) [ $# -ge 3 ] || die 2 "usage: create <dir> BP-XXX [--agreed ... | --decided ...]"; shift; cmd_create "$@" ;;
  graph)  if [ $# -eq 3 ]; then cmd_graph "$2" "$(realpath -m -- "$3")"
          elif [ $# -eq 5 ] && [ "$4" = --parent ]; then cmd_graph "$2" "$(realpath -m -- "$3")" "$5"
          else die 2 "usage: graph BP-XXX <out.json> [--parent N]"; fi ;;
  next)   [ $# -eq 2 ] || die 2 "usage: next <bp-issues.json>";              cmd_next "$(realpath -m -- "$2")" ;;
  mode)   [ $# -eq 2 ] || die 2 "usage: mode <bp-issues.json>";              cmd_mode "$(realpath -m -- "$2")" ;;
  digest) [ $# -eq 2 ] || die 2 "usage: digest <dir>";                       cmd_digest "$(realpath -m -- "$2")" ;;
  *) die 2 "usage: deliver.sh title|check|create|graph|next|mode|digest ..." ;;
esac
