#!/usr/bin/env bash
#
# Tests scripts/metrics/feature-report.sh (issue #371) from saved JSON. The run records are two
# comments as the agent-delivery plugin's run-record.sh publishes them, kept in fixtures/ (one
# pull request opened on #270, one run stopped on #272). Nothing reaches GitHub. These checks
# were part of run-record.test.sh before the tooling moved to atseandco/agent-delivery
# (issue #460), which keeps no product script.
#
#   bash scripts/metrics/feature-report.test.sh   # from the repository root

set -uo pipefail

FR="$PWD/scripts/metrics/feature-report.sh"
FX="$PWD/scripts/metrics/fixtures"
[ -f "$FR" ] || { echo "no such script: $FR" >&2; exit 2; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
pass=0; fail=0

expect() { # name expected-exit actual-exit
  if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass + 1))
  else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail + 1)); fi
}
ok() { # name condition
  if eval "$2"; then echo "PASS $1"; pass=$((pass + 1)); else echo "FAIL $1"; fail=$((fail + 1)); fi
}

D="$work/feature"; mkdir -p "$D"
echo '[{"number":270},{"number":272}]' > "$D/sub_issues.json"
jq -n --rawfile a "$FX/run-record-270.md" '[{body:$a},{body:"Maintainer time: 20 min, decision"},{body:"Maintainer time: 15 min, review"},{body:"Note: Maintainer time: 99 min, review"}]' > "$D/comments-270.json"
jq -n --rawfile a "$FX/run-record-272.md" '[{body:$a},{body:"Maintainer time: 10 min, merge"},{body:"Maintainer time: 5 min, nap"}]' > "$D/comments-272.json"
jq -n '[{body:"Maintainer time: 30 min, acceptance"},{body:"Maintainer time: 12 min, relay"}]' > "$D/comments-305.json"

bash "$FR" --from "$D" 305 --json > "$work/fr.json"; expect "feature-report" 0 $?
ok "report: runs and outcomes" '[ "$(jq -c "[.runs.count,.runs.by_outcome]" "$work/fr.json")" = "[2,{\"pr-opened\":1,\"stopped\":1}]" ]'
ok "report: cost over the runs that carry it" '[ "$(jq -r "[.runs.estimated_cost_usd,.runs.runs_with_cost]|join(\" \")" "$work/fr.json")" = "1.72 2" ]'
ok "report: governance and operations" '[ "$(jq -c "[.maintainer_minutes.governance.total,.maintainer_minutes.operations.total,.maintainer_minutes.total]" "$work/fr.json")" = "[50,37,87]" ]'
ok "report: unknown kind and quoted lines ignored" '[ "$(jq -r .maintainer_minutes.operations.review "$work/fr.json")" = 15 ]'
bash "$FR" --from "$D" 305 > "$work/fr.txt"; expect "feature-report text" 0 $?
ok "report text: maintainer line" 'grep -qF "Maintainer time: 87 min; governance 50 (decision 20, acceptance 30); operations 37" "$work/fr.txt"'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
