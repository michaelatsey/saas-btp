#!/usr/bin/env bash
#
# Tests the web application's deployment to staging (ADR-ARCH-087); nothing is deployed and no network is
# reached:
# - the steps of deploy-web-staging.yml, run in the workflow's order as its bash does, on a scratch repository
#   and against stubs of curl (Access and Coolify), docker, gh and sleep: which commits are refused, the
#   attestation, the ordering rule, the health check, the refusals, the end of the deployment;
# - the structure of that workflow, of its call by deliver-api-staging.yml, and the steps it shares with
#   deploy-api-staging.yml, which stay the same but for the names: deploy-api-staging.test.sh runs those against
#   the real curl.
#
#   bash scripts/ci/deploy-web-staging.test.sh   # from the repository root
#
# Needs bash, git, jq and python3 with PyYAML.

set -euo pipefail

WORKFLOW=.github/workflows/deploy-web-staging.yml
DELIVER=.github/workflows/deliver-api-staging.yml
API=.github/workflows/deploy-api-staging.yml
CI=.github/workflows/ci-api-images.yml
HELPER=scripts/ci/coolify-api.sh
for f in "$WORKFLOW" "$DELIVER" "$API" "$CI" "$HELPER"; do
  [ -f "$f" ] || { echo "no such file: $f" >&2; exit 2; }
done

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

pass=0
fail=0
ok() { echo "ok   - $1"; pass=$((pass + 1)); }
ko() { echo "FAIL - $1"; fail=$((fail + 1)); }

# ---------------------------------------------------------------- the workflows' structure
structure=0
mkdir "$work/steps"
python3 -I - "$WORKFLOW" "$DELIVER" "$API" "$CI" "$work/steps" > "$work/structure.txt" <<'PY' || structure=$?
import re, sys, yaml
workflow, deliver, api, ci, out = sys.argv[1:6]
def check(cond, text):
    print(("ok   - " if cond else "FAIL - ") + text)
def load(path):
    d = yaml.safe_load(open(path))
    return d, d.get("on", d.get(True))

d, on = load(workflow)
a, _ = load(api)
job, theirs = d["jobs"]["deploy"], a["jobs"]["deploy"]
SECRETS = ["COOLIFY_API_TOKEN", "COOLIFY_ACCESS_CLIENT_ID", "COOLIFY_ACCESS_CLIENT_SECRET"]
NAMED = {n: "${{ secrets.%s }}" % n for n in SECRETS}
check(set(on) == {"workflow_dispatch", "workflow_call"}, "workflow: dispatched by hand or called, nothing else")
check(job["concurrency"] == theirs["concurrency"] == {"group": "deploy-api-staging", "cancel-in-progress": False, "queue": "max"},
      "workflow: in the API deployment's concurrency group, no deployment cancelled")
check(job["environment"] == "staging" and job["permissions"] == {"contents": "read", "packages": "read", "attestations": "read"},
      "workflow: the staging Environment, read permissions only")
check(on["workflow_call"]["secrets"] == {n: {"required": True} for n in SECRETS}, "workflow: Coolify's three secrets are required of a caller, no other")

steps = job["steps"]
names = [s["name"] for s in steps]
order = ["Check the workflow runs from main", "Check the input is a full commit SHA", "Check out the repository",
         "Check the commit is on main", "Check the commit holds this workflow", "Log in to GHCR",
         "Resolve the digest of the commit's image", "Verify the attestation of the digest",
         "Check the Coolify settings and read the web application", "Apply the ordering rule",
         "Point the web application at the new digest", "Deploy the web application and wait for Coolify"]
check(names == order, "workflow: the commit, the attestation, the ordering rule, then the deployment, in that order")
check(not any("if" in s or "continue-on-error" in s for s in steps), "workflow: no step is skipped, nor its failure ignored")
check(not any("${{" in s.get("run", "") for s in steps), "workflow: no expression is interpolated into a script")
checkout = steps[2]["with"]
check(checkout.get("fetch-depth") == 0 and "ref" not in checkout and checkout.get("persist-credentials") is False,
      "workflow: main's own scripts, with the whole history")
calling = [s for s in steps if "$COOLIFY_URL/api" in s.get("run", "")]
check([s["name"] for s in calling] == [order[8], order[10], order[11]]
      and all({k: v for k, v in s["env"].items() if k in NAMED} == NAMED for s in calling)
      and not any("secrets.COOLIFY" in str(s) for s in steps if s not in calling),
      "workflow: the API token and the service token, in the steps that call Coolify only")
check({s["env"].get("APP_UUID") for s in calling} == {"${{ vars.COOLIFY_WEB_APPLICATION_UUID }}"}, "workflow: the web application, never another")
check(not any(re.search(r"\bcurl\b", s.get("run", "")) for s in steps), "workflow: Coolify is called through coolify-api.sh only")

# The steps shared with the API's deployment, the same but for the names.
def run(of, name): return next(s["run"] for s in of if s["name"] == name)
def code(text):
    text = text.lower().replace("web", "api").replace("api application", "api")
    return [l.strip() for l in text.splitlines() if l.strip() and not l.strip().startswith("#")]
def function(text):
    lines = text.splitlines()
    return code("\n".join(lines[next(i for i, l in enumerate(lines) if l.endswith("() {")):lines.index("}") + 1]))
def same(mine, other): return code(run(steps, mine)) == code(run(theirs["steps"], other))
check(function(run(steps, order[6])) == function(run(theirs["steps"], "Resolve the digests of the commit's images")),
      "workflow: the digest resolved as the API's deployment does")
check(function(run(steps, order[7])) == function(run(theirs["steps"], "Verify the attestations of both digests")),
      "workflow: the verification policy of the API's deployment")
check(same(order[9], "Apply the ordering rule"), "workflow: the ordering rule of the API's deployment")
check(same(order[10], "Point the API application at the new digest"), "workflow: the digest changed as the API's deployment does")
check(same(order[11], "Deploy the API and wait for Coolify"), "workflow: the deployment followed as the API's is")

for i, s in enumerate(steps):
    if "run" in s:
        open("%s/%02d.sh" % (out, i), "w").write(s["run"])

jobs = load(deliver)[0]["jobs"]
j = jobs.get("deploy-web", {})
check(j.get("uses") == "./" + workflow and "if" not in j, "deliver: the web application is deployed by this workflow")
check(sorted(j.get("needs", [])) == ["deploy", "deploy-identity", "publish"],
      "deliver: after the publication, the API and the identity host, and only when each succeeded (ADR-ARCH-087)")
check(j.get("with") == {"sha": "${{ github.event.workflow_run.head_sha }}"}, "deliver: the triggering run's commit")
check(j.get("secrets") == NAMED and j.get("permissions") == jobs["deploy"]["permissions"],
      "deliver: Coolify's three secrets by name, never the runner's, and the API deployment's permissions")

tests = [x for x in load(ci)[0]["jobs"]["api-images"]["steps"] if "scripts/ci/deploy-web-staging.test.sh" in x.get("run", "")]
check(len(tests) == 1 and tests[0].get("if") == "${{ !cancelled() }}", "ci: this test runs on every pull request")
PY
while IFS= read -r line; do
  case "$line" in
    "ok   - "*) pass=$((pass + 1)); echo "$line" ;;
    "FAIL - "*) fail=$((fail + 1)); echo "$line" ;;
  esac
done < "$work/structure.txt"
[ "$structure" -eq 0 ] || ko "structure: the checks stopped before their end (exit $structure); see the error above"

# ---------------------------------------------------------------- the stubs
# $STATE holds app.json (Coolify's application) and calls (what was asked, in order). Files change an answer:
# answer-<request>-<n>, a body and its HTTP status, for the nth such request; statuses, the deployment's in turn.
mkdir "$work/bin"
cat > "$work/bin/curl" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
config=$(cat)
for header in 'Authorization: Bearer test-token' 'CF-Access-Client-Id: test-id.access' 'CF-Access-Client-Secret: test-secret'; do
  grep -qxF "header = \"$header\"" <<<"$config" || { : > "$STATE/leak"; exit 99; }
done
[[ "$*" != *test-* ]] || { : > "$STATE/leak"; exit 99; }
method=GET data= url=
while [ $# -gt 0 ]; do
  case "$1" in
    --request) method=$2; shift ;;
    --data) data=$2; shift ;;
    --header | --max-time | --config | --write-out) shift ;;
    https://*) url=${1#https://coolify.test/api/v1} ;;
  esac
  shift
done
case "$method $url" in
  "GET /applications/web-1") kind=read ;;
  "PATCH /applications/web-1") kind=patch ;;
  "POST /deploy?uuid=web-1") kind=deploy ;;
  "GET /deployments/d-1") kind=follow ;;
  *) echo "stub: unexpected request $method $url" >&2; exit 99 ;;
esac
echo "$kind" >> "$STATE/calls"
nth=$(grep -c "^$kind\$" "$STATE/calls")
if [ -e "$STATE/answer-$kind-$nth" ]; then cat "$STATE/answer-$kind-$nth"; exit 0; fi
case "$kind" in
  read) cat "$STATE/app.json" ;;
  patch)
    jq -c --argjson d "$data" '. + $d' "$STATE/app.json" > "$STATE/app.tmp"; mv "$STATE/app.tmp" "$STATE/app.json"
    echo '{"uuid":"web-1"}' ;;
  deploy) echo '{"deployments":[{"message":"Application deployment queued.","deployment_uuid":"d-1"}]}' ;;
  follow)
    read -ra statuses < "$STATE/statuses"
    jq -nc --arg s "${statuses[nth-1]:-${statuses[-1]}}" '{deployment_uuid: "d-1", status: $s}' ;;
esac
printf '\n200 '
SH
cat > "$work/bin/sleep" <<'SH'
#!/usr/bin/env bash
SH
cat > "$work/bin/gh" <<'SH'
#!/usr/bin/env bash
[ "$1" = --version ] && { echo "gh version test"; exit 0; }
echo "$*" >> "$STATE/gh"
[ -z "${UNATTESTED:-}" ] || { echo "Error: $UNATTESTED"; exit 1; }
SH
# docker: the image of a commit has as digest its SHA followed by 24 digits.
cat > "$work/bin/docker" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
[ "$1 $2 $3" = "buildx imagetools inspect" ] || { echo "stub: unexpected docker $*" >&2; exit 99; }
reference=$4
case "$6" in
  *Manifest.Digest*) echo "\"sha256:${reference##*:sha-}000000000000000000000001\"" ;;
  *Labels*) digest=${reference##*@sha256:}; echo "{\"org.opencontainers.image.revision\":\"${REVISION:-${digest:0:40}}\"}" ;;
esac
SH
chmod +x "$work/bin/"*

# A repository whose main holds, in order: a commit before this workflow, the one that adds it, a later one.
repo=$work/repo
mkdir -p "$repo/scripts/ci" "$repo/$(dirname "$WORKFLOW")"
git init -q -b main "$repo"
g() { git -C "$repo" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false "$@"; }
cp "$HELPER" "$repo/scripts/ci/"
g add .; g commit -q -m before; BEFORE=$(g rev-parse HEAD)
cp "$WORKFLOW" "$repo/$WORKFLOW"
g add .; g commit -q -m adds; ADDS=$(g rev-parse HEAD)
g commit -q --allow-empty -m later; LATER=$(g rev-parse HEAD)
g update-ref refs/remotes/origin/main HEAD
g checkout -q -b aside; g commit -q --allow-empty -m aside; ASIDE=$(g rev-parse HEAD); g checkout -q main
IMAGE=ghcr.io/owner/saas-btp-web

n=0
# staging <commit>: a new Coolify whose web application runs that commit's image.
staging() {
  n=$((n + 1))
  STATE=$work/state-$n
  mkdir "$STATE"
  export STATE
  : > "$STATE/calls"; : > "$STATE/output"; : > "$STATE/gh"
  echo "in_progress finished" > "$STATE/statuses"
  jq -nc --arg n "$IMAGE" --arg t "sha256-${1}000000000000000000000001" \
    '{uuid: "web-1", docker_registry_image_name: $n, docker_registry_image_tag: $t, status: "running:healthy", health_check_enabled: true}' > "$STATE/app.json"
}
# app <jq filter>: changes the application. answer <request> <n> <HTTP status> <body>.
app() { jq -c "$1" "$STATE/app.json" > "$STATE/app.tmp"; mv "$STATE/app.tmp" "$STATE/app.json"; }
answer() { printf '%s\n%s ' "$4" "$3" > "$STATE/answer-$1-$2"; }
# run_workflow <event> <commit> [NAME=value ...]: the run steps in order, as Actions runs them; sets status, out.
run_workflow() {
  local event=$1 sha=$2 file code
  shift 2
  value() { sed -n "s/^$1=//p" "$STATE/output" | tail -1; }
  out= status=0
  for file in "$work/steps"/*.sh; do
    code=0
    out+=$(cd "$repo" && env PATH="$work/bin:$PATH" GITHUB_EVENT_NAME="$event" GITHUB_REF=refs/heads/main \
      GITHUB_REPOSITORY=owner/repo GITHUB_OUTPUT="$STATE/output" GITHUB_STEP_SUMMARY="$STATE/summary" \
      SHA="$sha" WEB_IMAGE="$IMAGE" WEB_DIGEST="$(value web)" CURRENT_IMAGE="$(value image)" CURRENT_TAG="$(value tag)" \
      COOLIFY_URL=https://coolify.test APP_UUID=web-1 COOLIFY_API_TOKEN=test-token \
      COOLIFY_ACCESS_CLIENT_ID=test-id.access COOLIFY_ACCESS_CLIENT_SECRET=test-secret "$@" \
      timeout 60 bash --noprofile --norc -eo pipefail "$file" 2>&1)$'\n' || code=$?
    if [ "$code" -ne 0 ]; then status=$code; return; fi
  done
}
# expect <success|failure> <requests to Coolify> <label> [text of an ::error:: line]
expect() {
  local got=failure
  [ "$status" -ne 0 ] || got=success
  if [ "$got" = "$1" ] && [ "$(tr '\n' ' ' < "$STATE/calls" | sed 's/ $//')" = "$2" ] && [ ! -e "$STATE/leak" ] \
      && { [ "$1" = success ] || grep '^::error::' <<<"$out" | grep -qF -- "${4:-}"; } \
      && ! grep -qE 'test-(token|id|secret)' <<<"$out"; then ok "$3"
  else ko "$3 (exit $status, requests '$(tr '\n' ' ' < "$STATE/calls")'): $out"; fi
}
points_at() { [ "$(jq -r .docker_registry_image_tag "$STATE/app.json")" = "sha256-${1}000000000000000000000001" ]; }
ALL="read patch deploy follow follow read"

# ---------------------------------------------------------------- a deployment
for event in workflow_run workflow_dispatch; do
  staging "$ADDS"
  run_workflow "$event" "$LATER"
  expect success "$ALL" "$event: deploys"
  points_at "$LATER" && ok "$event: the commit's digest" || ko "$event: the commit's digest: $(cat "$STATE/app.json")"
done
if [ "$(cat "$STATE/gh")" = "attestation verify oci://$IMAGE@sha256:${LATER}000000000000000000000001 --repo owner/repo --signer-workflow owner/repo/.github/workflows/publish-api-images.yml --source-ref refs/heads/main" ]; then
  ok "attestation: the digest that is deployed, with the policy of ADR-ARCH-030 point 6"
else ko "attestation: the digest that is deployed, with the policy of ADR-ARCH-030 point 6: $(cat "$STATE/gh")"; fi

# ---------------------------------------------------------------- the commits refused, before any call to Coolify
for event in workflow_run workflow_dispatch; do
  staging "$BEFORE"
  run_workflow "$event" "$BEFORE"
  expect failure "" "$event: refuses a commit older than this workflow" "ADR-ARCH-087"
  staging "$BEFORE"
  run_workflow "$event" "$ADDS"
  expect success "$ALL" "$event: accepts the commit that added this workflow"
done
staging "$ADDS"; run_workflow workflow_dispatch "$LATER" GITHUB_REF=refs/heads/aside
expect failure "" "refuses to run from another ref than main" "from main"
staging "$ADDS"; run_workflow workflow_dispatch "${LATER:0:12}"
expect failure "" "refuses a short SHA" "full lowercase commit SHA"
staging "$ADDS"; run_workflow workflow_dispatch "$ASIDE"
expect failure "" "refuses a commit that is not on main" "is not on main"
staging "$ADDS"; run_workflow workflow_dispatch "$LATER" REVISION="$ADDS"
expect failure "" "refuses an image built from another commit" "has revision"
for said in "No attestations found" "connection refused"; do
  staging "$ADDS"; run_workflow workflow_dispatch "$LATER" UNATTESTED="$said"
  expect failure "" "attestation: '$said': nothing is touched" "t is not deployed"
done

# ---------------------------------------------------------------- the ordering rule
staging "$LATER"; run_workflow workflow_run "$ADDS"
expect failure "read" "order: an automatic run never goes back" "Ordering rule"
staging "$LATER"; run_workflow workflow_dispatch "$ADDS"
expect success "$ALL" "order: a run by hand may go back"
staging "$BEFORE"; run_workflow workflow_run "$LATER"
expect success "$ALL" "order: an application created from an earlier image, for the first deployment"
staging "$ADDS"; app '.docker_registry_image_name += "@sha256"'; run_workflow workflow_run "$LATER"
expect failure "read" "order: the name Coolify gives an application created from a digest" "@sha256"
staging "$ADDS"; app '.docker_registry_image_tag = "latest"'; run_workflow workflow_run "$LATER"
expect failure "read" "order: a tag that is not a digest" "is not a digest"
staging "$ASIDE"; run_workflow workflow_run "$LATER"
expect failure "read" "order: a commit that is not on main" "is not a commit on main"

# ---------------------------------------------------------------- the health check
for value in false null '"true"'; do
  staging "$ADDS"; app ".health_check_enabled = $value"; run_workflow workflow_dispatch "$LATER"
  expect failure "read" "health check: $value in Coolify: the image is left as it is" "health check"
done

# ---------------------------------------------------------------- the refusals and failures
staging "$ADDS"; run_workflow workflow_dispatch "$LATER" APP_UUID=
expect failure "" "settings: no application uuid" "COOLIFY_WEB_APPLICATION_UUID"
for refusal in '401 <html>' '401 {"message":"Unauthenticated."}' '500 {"message":"Server Error"}'; do
  asked=
  for request in read-1:"could not be read" patch-1:"did not take the new image" deploy-1:"did not take the deployment request" read-2:"once its deployment had finished"; do
    staging "$ADDS"
    at=${request%%:*}
    answer "${at%-*}" "${at#*-}" "${refusal%% *}" "${refusal#* }"
    run_workflow workflow_run "$LATER"
    case "$at" in read-1) asked="read" ;; patch-1) asked="read patch" ;; deploy-1) asked="read patch deploy" ;; read-2) asked=$ALL ;; esac
    expect failure "$asked" "refusal: $refusal to $at" "${request#*:}"
  done
done
staging "$ADDS"; answer deploy 1 200 '{"deployments":[{"message":"Deployment already queued for this commit.","deployment_uuid":"d-9"}]}'
run_workflow workflow_run "$LATER"
expect failure "read patch deploy" "deployment: one already queued is not taken for this one" "did not queue a new deployment"
for ended in failed cancelled-by-user; do
  staging "$ADDS"; echo "in_progress $ended" > "$STATE/statuses"; run_workflow workflow_run "$LATER"
  expect failure "read patch deploy follow follow" "deployment: $ended" "ended as '$ended'"
done
staging "$ADDS"; answer read 2 200 "$(jq -c --arg t "sha256-${ADDS}000000000000000000000001" '.docker_registry_image_tag = $t' "$STATE/app.json")"
run_workflow workflow_run "$LATER"
expect failure "$ALL" "last reading: another digest than the one deployed" "does not point at"

echo "deploy-web-staging.test.sh: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
