#!/usr/bin/env bash
#
# Tests the identity host's deployment to staging (ADR-ARCH-085); nothing is deployed and no network is
# reached:
# - scripts/ci/coolify-single-instance.sh, and coolify-api.sh through it, against a stub Coolify that keeps its state from one run to
#   the next: one instance never two, a deployment that outlived the run that asked for it included;
# - scripts/ci/identity-image-changed.sh, on a scratch repository and on this repository's Dockerfile;
# - the steps of deploy-identity-staging.yml, run in the workflow's order as its bash does, with stubs
#   of docker and gh: attestations, ordering rule, skip, runner, replacement;
# - the structure of that workflow, of its call by deliver-api-staging.yml, and the schedule that
#   check-supabase-auth-settings.yml no longer has.
#
#   bash scripts/ci/deploy-identity-staging.test.sh   # from the repository root
#
# Needs bash, git, jq, GNU date and python3 with PyYAML.

set -euo pipefail

WORKFLOW=.github/workflows/deploy-identity-staging.yml
DELIVER=.github/workflows/deliver-api-staging.yml
API=.github/workflows/deploy-api-staging.yml
SETTINGS=.github/workflows/check-supabase-auth-settings.yml
CI=.github/workflows/ci-api-images.yml
COOLIFY=scripts/ci/coolify-single-instance.sh
HELPER=scripts/ci/coolify-api.sh
CHANGED=scripts/ci/identity-image-changed.sh
for f in "$WORKFLOW" "$DELIVER" "$API" "$SETTINGS" "$CI" "$COOLIFY" "$HELPER" "$CHANGED"; do
  [ -f "$f" ] || { echo "no such file: $f" >&2; exit 2; }
done
root=$PWD

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

pass=0
fail=0
ok() { echo "ok   - $1"; pass=$((pass + 1)); }
ko() { echo "FAIL - $1"; fail=$((fail + 1)); }

# ---------------------------------------------------------------- the workflows' structure
structure=0
mkdir "$work/steps"
python3 -I - "$WORKFLOW" "$DELIVER" "$API" "$SETTINGS" "$CI" "$COOLIFY" "$work/steps" > "$work/structure.txt" <<'PY' || structure=$?
import re, sys, yaml
workflow, deliver, api, settings, ci, coolify, out = sys.argv[1:8]
def check(cond, text):
    print(("ok   - " if cond else "FAIL - ") + text)
def load(path):
    d = yaml.safe_load(open(path))
    return d, d.get("on", d.get(True))

d, on = load(workflow)
check(set(on) == {"workflow_dispatch", "workflow_call"}, "workflow: dispatched by hand or called, nothing else")
job = d["jobs"]["deploy"]
a, _ = load(api)
check(job["concurrency"] == a["jobs"]["deploy"]["concurrency"] == {"group": "deploy-api-staging", "cancel-in-progress": False, "queue": "max"},
      "workflow: in the API deployment's concurrency group, no deployment cancelled")
check(job["environment"] == "staging" and job["permissions"] == {"contents": "read", "packages": "read", "attestations": "read"},
      "workflow: the staging Environment, read permissions only")

steps = job["steps"]
names = [s["name"] for s in steps]
order = ["Check the workflow runs from main", "Check the input is a full commit SHA", "Check out the repository",
         "Check the commit is on main", "Log in to GHCR", "Resolve the digests of the commit's images",
         "Verify the attestations of both digests", "Check Coolify and read the identity host application",
         "Apply the ordering rule", "Wait for earlier deployments, and decide whether to deploy",
         "Fetch the runner's connection string from Doppler", "Run the migration runner", "Replace the identity host"]
check(names == order, "workflow: verification, ordering, decision, runner, replacement, in that order")
skip = "steps.decide.outputs.skip != 'true'"
check([s["name"] for s in steps if "if" in s] == order[-3:] and all(s["if"] == skip for s in steps[-3:]),
      "workflow: only the runner and the replacement depend on the decision, and no step runs after a failure")
check(not any("continue-on-error" in s for s in steps), "workflow: no step's failure is ignored")
check(not any("${{" in s.get("run", "") for s in steps), "workflow: no expression is interpolated into a script")
check([s["name"] for s in steps if "steps.doppler.outputs.MIGRATIONS_CONNECTION_STRING" in str(s.get("env", {}))] == ["Run the migration runner"],
      "workflow: only the runner's step receives the connection string")
checkout = steps[2]["with"]
check(checkout.get("fetch-depth") == 0 and "ref" not in checkout and checkout.get("persist-credentials") is False,
      "workflow: main's own scripts, with the whole history")
uuids = {s["env"]["APP_UUID"] for s in steps if "APP_UUID" in s.get("env", {})}
service = {n: "${{ secrets.%s }}" % n for n in ("COOLIFY_API_TOKEN", "COOLIFY_ACCESS_CLIENT_ID", "COOLIFY_ACCESS_CLIENT_SECRET")}
calling = [s for s in steps if "coolify-single-instance.sh" in s.get("run", "")]
check(len(calling) == 3 and all({k: v for k, v in s["env"].items() if k in service} == service for s in calling)
      and not any("secrets.COOLIFY" in str(s) for s in steps if s not in calling),
      "workflow: the API token and Access's service token, in the steps that call Coolify only")
check(on["workflow_call"]["secrets"] == {n: {"required": True} for n in ["DOPPLER_MIGRATOR_TOKEN", *service]},
      "workflow: the four secrets are required of a caller")
check(uuids == {"${{ vars.COOLIFY_IDENTITY_APPLICATION_UUID }}"}, "workflow: the identity host application, never the API's")

# The steps copied from the API's deployment stay the same but for the image's name.
def same(name, theirs=None):
    mine = next(s["run"] for s in steps if s["name"] == name)
    other = next(s["run"] for s in a["jobs"]["deploy"]["steps"] if s["name"] == (theirs or name))
    code = lambda t: [l.strip() for l in t.replace("IDENTITY", "API").replace("identity", "api").splitlines() if l.strip()]
    return code(mine) == code(other)
check(same("Resolve the digests of the commit's images"), "workflow: the digests resolved as the API's deployment does")
check(same("Verify the attestations of both digests"), "workflow: the verification policy of the API's deployment")

limits = dict((k, int(v)) for k, v in re.findall(r"^([A-Z]+_LIMIT)=(\d+)$", open(coolify).read(), re.M))
hold = int(re.search(r"^STOPPED_FOR=(\d+)$", open(coolify).read(), re.M).group(1))
total = 3 * limits["SETTLED_LIMIT"] + 2 * hold + limits["STOP_LIMIT"] + limits["DEPLOYMENT_LIMIT"] + limits["HEALTHY_LIMIT"]
check(job["timeout-minutes"] * 60 >= total + 15 * 60, "workflow: the job outlasts the script's limits by 15 minutes (%d s for %d s)" % (job["timeout-minutes"] * 60, total))

for i, s in enumerate(steps):
    if "run" in s:
        open("%s/%02d.sh" % (out, i), "w").write(s["run"])

jobs = load(deliver)[0]["jobs"]
j = jobs.get("deploy-identity", {})
check(j.get("uses") == "./" + workflow and j.get("needs") == "publish" and "if" not in j,
      "deliver: the identity host is deployed once every image is published, whatever becomes of the API's deployment")
check(j.get("with") == jobs["deploy"]["with"] == {"sha": "${{ github.event.workflow_run.head_sha }}"}, "deliver: the triggering run's commit")
check(j.get("secrets") == jobs["deploy"]["secrets"] and j.get("permissions") == jobs["deploy"]["permissions"],
      "deliver: the API deployment's secrets by name, and its permissions")

s, on = load(settings)
check(set(on) == {"workflow_dispatch"}, "settings check: by hand only, no schedule")
check("inputs.environment ||" not in open(settings).read(), "settings check: no default left for a schedule")

tests = [x for x in load(ci)[0]["jobs"]["api-images"]["steps"] if "scripts/ci/deploy-identity-staging.test.sh" in x.get("run", "")]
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
# Coolify's state is a directory: version, image, tag, status, deployments.json (newest first). Every
# request is written to calls. A test changes what happens next with files on-<request>, sourced after
# the request is answered, and on-sleep, sourced at each wait; a file fail-<request> refuses it.
# The clock is the stub's: it starts at $NOW and only sleep moves it.
mkdir "$work/bin"
NOW=1800000000
cat > "$work/bin/curl" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
cat > "$STATE/stdin"
# Every call: the three headers in the config, and none of their values in the arguments.
for header in 'Authorization: Bearer test-token' 'CF-Access-Client-Id: test-id.access' 'CF-Access-Client-Secret: test-secret'; do
  grep -qxF "header = \"$header\"" "$STATE/stdin" || { echo "stub: no header $header" >&2; : > "$STATE/no-header"; exit 99; }
done
[[ "$*" != *test-* ]] || { echo "stub: a credential in the arguments" >&2; : > "$STATE/no-header"; exit 99; }
# respond <status> [address]: what --write-out asks for, after the body.
respond() { printf '\n%s %s' "$1" "${2:-}"; }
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
  "GET /version") kind=version ;;
  "GET /deployments/applications/app-1?"*) kind=list ;;
  "GET /deployments/"*) kind=follow ;;
  "GET /applications/app-1") kind=app ;;
  "POST /applications/app-1/stop?docker_cleanup=false") kind=stop ;;
  "PATCH /applications/app-1") kind=patch ;;
  "POST /deploy?uuid=app-1") kind=deploy ;;
  "POST /deployments/"*"/cancel") kind=cancel ;;
  *) echo "stub: unexpected request $method $url" >&2; exit 99 ;;
esac
echo "$kind" >> "$STATE/calls"
# A slow Coolify: every answer takes $STATE/slow seconds.
if [ -e "$STATE/slow" ]; then echo $(($(cat "$STATE/clock") + $(cat "$STATE/slow"))) > "$STATE/clock"; fi
if [ -e "$STATE/fail-$kind" ]; then echo '{"message":"Server Error"}'; respond 500; exit 0; fi
# $STATE/refusal: who refuses every call, and how.
# $STATE/refuse-once-<request>: the same, for the next such request only.
refusal=$(cat "$STATE/refusal" 2>/dev/null || true)
if [ -e "$STATE/refuse-once-$kind" ]; then refusal=$(cat "$STATE/refuse-once-$kind"); rm "$STATE/refuse-once-$kind"; fi
case "$refusal" in
  html-200) echo '<html>'; respond 200; exit 0 ;;
  access-401) echo '<!DOCTYPE html><html>'; respond 401; exit 0 ;;
  access-302) echo '<html>'; respond 302 'https://team.cloudflareaccess.com/cdn-cgi/access/login?meta=signed-value'; exit 0 ;;
  coolify-401) echo '{"message":"Unauthenticated."}'; respond 401; exit 0 ;;
esac
. "$STUBS/state.sh"
case "$kind" in
  version) cat "$STATE/version" ;;
  list)
    if [ -e "$STATE/list-answer" ]; then cat "$STATE/list-answer"
    else
      skip=$(sed -E 's/.*skip=([0-9]+).*/\1/' <<<"$url") take=$(sed -E 's/.*take=([0-9]+).*/\1/' <<<"$url")
      jq -c --argjson s "$skip" --argjson t "$take" '{count: length, deployments: .[$s:$s+$t]}' "$STATE/deployments.json"
    fi ;;
  # The container is there unless the application is stopped; $STATE/present and $STATE/server say otherwise.
  app)
       present=true; if [[ "$(cat "$STATE/status")" == exited* ]]; then present=false; fi
       if [ -e "$STATE/present" ]; then present=$(cat "$STATE/present"); fi
       jq -nc --argjson p "$present" --argjson r "$(cat "$STATE/server" 2>/dev/null || echo true)" --arg i "$(cat "$STATE/image")" --arg t "$(cat "$STATE/tag")" --arg s "$(cat "$STATE/status")" \
         '{uuid: "app-1", docker_registry_image_name: $i, docker_registry_image_tag: $t, status: $s, server_status: $r}
          + (if $p == "missing" then {} else {container_present: $p} end)' ;;
  stop) echo '{"message":"Application stopping request queued."}'; echo exited > "$STATE/status"; rm -f "$STATE/present" ;;
  patch)
    jq -r .docker_registry_image_name <<<"$data" > "$STATE/image"
    jq -r .docker_registry_image_tag <<<"$data" > "$STATE/tag"
    echo '{"uuid":"app-1"}' ;;
  deploy)
    if [ -e "$STATE/queue-nothing" ]; then echo '{"deployments":[]}'; respond 200; exit 0; fi
    # A container still there when another is deployed: two instances.
    if [ "$(cat "$STATE/present" 2>/dev/null)" = true ]; then : > "$STATE/overlap"; fi
    uuid="d-$(jq length "$STATE/deployments.json")"
    add "$uuid" in_progress
    jq -nc --arg u "$uuid" '{deployments: [{message: "Application deployment queued.", deployment_uuid: $u}]}' ;;
  follow)
    uuid=${url#/deployments/}
    # A deployment ends at its second reading, as $STATE/result says.
    if [ "$(grep -c '^follow$' "$STATE/calls")" -ge 2 ] && [ -s "$STATE/result" ]; then
      result=$(cat "$STATE/result")
      set_status "$uuid" "$result"
      if [ "$result" = finished ]; then echo running:healthy > "$STATE/status"; fi
    fi
    jq -c --arg u "$uuid" '.[] | select(.deployment_uuid == $u)' "$STATE/deployments.json" ;;
  cancel) uuid=${url#/deployments/}; set_status "${uuid%/cancel}" cancelled-by-user; echo '{"message":"Deployment cancelled successfully."}' ;;
esac
if [ -e "$STATE/on-$kind" ]; then . "$STATE/on-$kind"; fi
respond 200
SH
cat > "$work/state.sh" <<'SH'
clock() { cat "$STATE/clock"; }
at() { /usr/bin/env -i /bin/date -u -d "@$1" +%Y-%m-%dT%H:%M:%S.000000Z; }
# add <uuid> <status> [age in seconds]: a deployment, the newest.
add() {
  jq -c --arg u "$1" --arg s "$2" --arg d "$(at $(($(clock) - ${3:-0})))" \
    '[{deployment_uuid: $u, status: $s, updated_at: $d}] + .' "$STATE/deployments.json" > "$STATE/d.tmp"
  mv "$STATE/d.tmp" "$STATE/deployments.json"
}
set_status() {
  jq -c --arg u "$1" --arg s "$2" --arg d "$(at "$(clock)")" \
    'map(if .deployment_uuid == $u then .status = $s | .updated_at = $d else . end)' "$STATE/deployments.json" > "$STATE/d.tmp"
  mv "$STATE/d.tmp" "$STATE/deployments.json"
}
# once: true the first time a hook runs, false afterwards.
once() { [ ! -e "$STATE/once-$1" ] && : > "$STATE/once-$1"; }
SH
cat > "$work/bin/sleep" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
. "$STUBS/state.sh"
echo $(($(clock) + $1)) > "$STATE/clock"
echo sleep >> "$STATE/sleeps"
if [ -e "$STATE/on-sleep" ]; then . "$STATE/on-sleep"; fi
SH
cat > "$work/bin/date" <<'SH'
#!/usr/bin/env bash
if [ "$*" = "-u +%s" ]; then cat "$STATE/clock"; else exec /bin/date "$@"; fi
SH
cat > "$work/bin/gh" <<'SH'
#!/usr/bin/env bash
[ "$1" = --version ] && { echo "gh version test"; exit 0; }
echo "gh $*" >> "$STATE/gh"
for refused in ${UNATTESTED:-}; do
  [[ "$*" != *"$refused"* ]] || { echo "Error: No attestations found" ; exit 1; }
done
SH
# docker: the images of a commit have as digest its SHA followed by 24 digits, by image.
cat > "$work/bin/docker" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
case "$1" in
  run)
    echo "$*" >> "$STATE/docker-run"
    echo runner >> "$STATE/calls"
    [ -n "$ConnectionStrings__Migrations" ]
    exit "${RUNNER_EXIT:-0}" ;;
  buildx)
    reference=$4 format=$6
    pad=000000000000000000000001; [[ "$reference" != *saas-btp-migrator* ]] || pad=000000000000000000000002
    case "$format" in
      *Manifest.Digest*) echo "\"sha256:${reference##*:sha-}$pad\"" ;;
      *Labels*) digest=${reference##*@sha256:}; echo "{\"org.opencontainers.image.revision\":\"${digest:0:40}\"}" ;;
    esac ;;
  *) echo "stub: unexpected docker $*" >&2; exit 99 ;;
esac
SH
chmod +x "$work/bin/"*

IMAGE=ghcr.io/owner/saas-btp-identity
OLD=sha256:$(printf 'a%.0s' {1..64})
NEW=sha256:$(printf 'b%.0s' {1..64})

n=0
# coolify_state <status>: a new Coolify whose application points at $OLD, deployed a day ago.
coolify_state() {
  n=$((n + 1))
  STATE=$work/state-$section-$n
  mkdir "$STATE"
  export STATE STUBS=$work
  echo $NOW > "$STATE/clock"
  echo '"4.7.13"' > "$STATE/version"
  echo "$IMAGE" > "$STATE/image"
  echo "sha256-${OLD#sha256:}" > "$STATE/tag"
  echo "$1" > "$STATE/status"
  echo finished > "$STATE/result"
  echo '[]' > "$STATE/deployments.json"
  : > "$STATE/calls"; : > "$STATE/sleeps"
  . "$work/state.sh"
  add d-first finished 86400
}
# coolify <arguments>: a run of the script against that state; sets status and out.
coolify() {
  : > "$STATE/calls"; : > "$STATE/sleeps"
  set +e
  out=$(PATH="$work/bin:$PATH" COOLIFY_URL=https://coolify.test APP_UUID=app-1 COOLIFY_API_TOKEN=test-token \
        COOLIFY_ACCESS_CLIENT_ID="${CLIENT_ID-test-id.access}" COOLIFY_ACCESS_CLIENT_SECRET="${CLIENT_SECRET-test-secret}" \
        timeout 120 bash "$root/$COOLIFY" "$@" 2>&1)
  status=$?
  set -e
}
# The requests that change something, in order, on one line.
changes() { grep -E '^(stop|patch|deploy|cancel|runner)$' "$STATE/calls" | tr '\n' ' ' | sed 's/ $//' || true; }
# expect <success|failure> <changes> <label> [text of the output]
expect() {
  local got=failure
  [ "$status" -ne 0 ] || got=success
  if [ "$got" = "$1" ] && [ "$(changes)" = "$2" ] && { [ "$1" = success ] || grep -q '^::error::' <<<"$out"; } \
      && grep -qF -- "${4:-}" <<<"$out" && ! grep -qE 'test-(token|id|secret)|signed-value' <<<"$out"; then ok "$3"
  else ko "$3 (exit $status, changes '$(changes)'): $out"; fi
}
points_at() { [ "$(cat "$STATE/tag")" = "sha256-${1#sha256:}" ]; }

# The scratch repositories' helpers, on the one $repo names.
DOCKERFILE=apps/api/src/hosts/SaasBtp.Identity/Dockerfile
g() { git -C "$repo" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false "$@"; }
# commit <path> <content>: one commit that writes the path; prints its SHA.
commit() {
  mkdir -p "$(dirname "$repo/$1")"
  printf '%s\n' "$2" > "$repo/$1"
  g add -A; g commit -q -m "$1"
  g rev-parse HEAD
}

# The sections below are functions, run side by side at the end; their bodies are not indented.
section=
# ---------------------------------------------------------------- the replacement
replacement() {
coolify_state running:healthy
coolify replace "$IMAGE" "$NEW"
expect success "stop patch deploy" "replace: stops, changes the digest, deploys, in that order"
points_at "$NEW" && ok "replace: the application points at the digest given" || ko "replace: the application points at the digest given"
[ "$(uniq "$STATE/calls" | tr '\n' ' ' | sed 's/ follow.*//')" = "version list app stop app list app patch deploy" ] \
  && ok "replace: the deployments are read before the stop and again before the digest changes" \
  || ko "replace: the deployments are read before the stop and again before the digest changes: $(tr '\n' ' ' < "$STATE/calls")"

for stopped in exited exited:unhealthy; do
  coolify_state "$stopped"
  coolify replace "$IMAGE" "$NEW"
  expect success "patch deploy" "replace: an application already '$stopped' is not asked to stop"
  coolify_state running:healthy
  echo "echo $stopped > \"\$STATE/status\"" > "$STATE/on-stop"
  coolify replace "$IMAGE" "$NEW"
  expect success "stop patch deploy" "replace: '$stopped' after the stop counts as stopped"
done
for state in running:healthy running:unhealthy restarting degraded:unhealthy exiting starting:unknown; do
  coolify_state running:healthy
  echo "echo $state > \"\$STATE/status\"" > "$STATE/on-stop"
  coolify replace "$IMAGE" "$NEW"
  expect failure "stop" "replace: '$state' after the stop is not stopped: no digest, no deployment" "not proved stopped"
done
# "exited" is also what Coolify writes, once, when it fails to reach the server: the container runs.
coolify_state exited
echo 'if [ "$(wc -l < "$STATE/sleeps")" -eq 6 ]; then echo running:healthy > "$STATE/status"; fi' > "$STATE/on-sleep"
coolify replace "$IMAGE" "$NEW"
expect success "stop patch deploy" "replace: an 'exited' that does not last is not a stop: the application is stopped first"
coolify_state running:healthy
echo 'if [ "$(wc -l < "$STATE/sleeps")" -eq 6 ]; then echo running:healthy > "$STATE/status"; fi' > "$STATE/on-sleep"
coolify replace "$IMAGE" "$NEW"
expect failure "stop" "replace: nor after a stop: no digest, no deployment" "not read as stopped any more"

# A server Coolify cannot reach for longer than the hold: "exited" all along, the old container alive.
for proof in 'true true' 'null true' '"missing" true' 'true false' 'false false'; do
  read -r present server <<<"$proof"
  coolify_state exited
  echo "$present" > "$STATE/present"; echo "$server" > "$STATE/server"
  # The stop fails: Coolify leaves everything as it was.
  echo "echo '$present' > \"\$STATE/present\"" > "$STATE/on-stop"
  coolify replace "$IMAGE" "$NEW"
  expect failure "stop" "replace: 'exited' for good with container_present $present, server reached $server: no digest, no deployment" "not proved stopped"
  points_at "$OLD" || ko "replace: the digest was expected to be left ($proof)"
done
coolify_state exited
echo true > "$STATE/present"
coolify replace "$IMAGE" "$NEW"
expect success "stop patch deploy" "replace: 'exited' with the container still there: stopped first, once the server is reached"
coolify_state running:healthy
echo 'if [ "$(wc -l < "$STATE/sleeps")" -eq 6 ]; then echo false > "$STATE/server"; fi' > "$STATE/on-sleep"
coolify replace "$IMAGE" "$NEW"
expect failure "stop" "replace: a server lost after the stop: no digest, no deployment" "not read as stopped any more"

# Once the host is down, one failed answer must not leave it there.
coolify_state running:healthy
echo 'if [ "$(grep -c "^list$" "$STATE/calls")" -eq 2 ] && once app; then : > "$STATE/fail-app"; fi' > "$STATE/on-list"
echo 'rm -f "$STATE/fail-app"' > "$STATE/on-sleep"
coolify replace "$IMAGE" "$NEW"
expect success "stop patch deploy" "replace: a status that cannot be read once after the stop is read again"
coolify_state running:healthy
: > "$STATE/fail-patch"
echo 'if grep -q "^patch$" "$STATE/calls"; then rm -f "$STATE/fail-patch"; fi' > "$STATE/on-sleep"
coolify replace "$IMAGE" "$NEW"
expect success "stop patch patch deploy" "replace: a digest refused once is sent again"
coolify_state running:healthy
: > "$STATE/fail-patch"
coolify replace "$IMAGE" "$NEW"
expect failure "stop patch patch patch" "replace: a digest refused three times is not deployed" "nothing is deployed"

# The limits hold on the clock: with answers of 25 s, a run that waits for everything ends in the job's time.
coolify_state running:healthy
echo 25 > "$STATE/slow"; : > "$STATE/result"
coolify replace "$IMAGE" "$NEW"
elapsed=$(($(cat "$STATE/clock") - NOW))
if [ "$status" -ne 0 ] && [ "$(changes)" = "stop patch deploy cancel" ] && [ "$elapsed" -lt 2000 ]; then ok "replace: slow answers count in the limits"
else ko "replace: slow answers count in the limits (exit $status, $elapsed s, changes '$(changes)')"; fi

coolify_state running:healthy
: > "$STATE/fail-stop"
coolify replace "$IMAGE" "$NEW"
expect failure "stop" "replace: a refused stop changes no digest"

coolify_state running:healthy
echo failed > "$STATE/result"
coolify replace "$IMAGE" "$NEW"
expect failure "stop patch deploy" "replace: a deployment that fails fails the run, and is not cancelled" "ended as 'failed'"

coolify_state running:healthy
echo 'if [ "$(grep -c "^follow$" "$STATE/calls")" -ge 2 ]; then echo running:unhealthy > "$STATE/status"; fi' > "$STATE/on-follow"
coolify replace "$IMAGE" "$NEW"
expect failure "stop patch deploy" "replace: a finished deployment whose application is not running:healthy fails" "not reported running:healthy"

coolify_state running:healthy
echo "echo sha256-0 > \"\$STATE/tag\"" > "$STATE/on-deploy"
coolify replace "$IMAGE" "$NEW"
expect failure "stop patch deploy" "replace: an application that points elsewhere in the end fails" "not at $IMAGE@$NEW"

coolify_state running:healthy
coolify replace "$IMAGE" latest
expect failure "" "replace: refuses what is not a digest"

}

# ---------------------------------------------------------------- Coolify's version
version() {
for version in '"4.5.1"' 4.5.1 v4.7.13 4.10.0 5.0.0; do
  coolify_state running:healthy
  echo "$version" > "$STATE/version"
  coolify check-version
  expect success "" "version: $version is accepted"
done
for version in 4.5.0 4.4.6 '"4.4.99"' 3.12.36 4.5.1-beta.1 4.5 '' '{"message":"Unauthenticated."}'; do
  coolify_state running:healthy
  echo "$version" > "$STATE/version"
  coolify replace "$IMAGE" "$NEW"
  expect failure "" "version: '$version' changes nothing"
done
coolify_state running:healthy
: > "$STATE/fail-version"
coolify check-version
expect failure "" "version: an answer that fails is refused"

}

# ---------------------------------------------------------------- the refusals, Access's and Coolify's
# The text that each refusal's error holds.
refused_by() { if [[ "$1" == access-* ]]; then echo "Cloudflare Access refused"; else echo "Coolify refused"; fi; }
setting_of() { if [[ "$1" == access-* ]]; then echo COOLIFY_ACCESS_CLIENT_SECRET; else echo COOLIFY_API_TOKEN; fi; }
refusals() {
for refusal in access-401 access-302 coolify-401; do
  for command in check-version read wait-settled "replace $IMAGE $NEW"; do
    coolify_state running:healthy
    echo "$refusal" > "$STATE/refusal"
    read -ra words <<<"$command"
    coolify "${words[@]}"
    expect failure "" "refusal: $refusal to ${command%% *}: says who, and changes nothing" "$(refused_by "$refusal")"
    grep -q "^::error::.*$(setting_of "$refusal")" <<<"$out" || ko "refusal: $refusal to ${command%% *}: the setting is expected: $out"
  done
  staging "$A" running:healthy
  echo "$refusal" > "$STATE/refusal"
  run_workflow workflow_dispatch "$B"
  expect failure "" "refusal: $refusal stops the workflow at its first call, before the runner" "$(refused_by "$refusal")"
  [ "$(cat "$STATE/calls")" = version ] || ko "refusal: $refusal: one call is expected: $(tr '\n' ' ' < "$STATE/calls")"
done
# A refusal that the next request would not meet: final while nothing is changed, the runner included.
for refusal in access-401 access-302 coolify-401 html-200; do
  staging "$A" running:healthy
  echo "$refusal" > "$STATE/refuse-once-list"
  run_workflow workflow_dispatch "$B"
  expect failure "" "refusal: one $refusal to the listing is final before the runner" "Staging is left untouched"
  [ "$(tr '\n' ' ' < "$STATE/calls")" = "version app list " ] || ko "refusal: one $refusal: no other call is expected: $(tr '\n' ' ' < "$STATE/calls")"
  coolify_state exited
  echo "echo $refusal > \"\$STATE/refuse-once-app\"; rm \"\$STATE/on-sleep\"" > "$STATE/on-sleep"
  coolify replace "$IMAGE" "$NEW"
  expect failure "" "refusal: one $refusal is final while the application is only watched" "it is left as it is"
  # The application is down: giving up on one answer would leave it there.
  for request in list app; do
    coolify_state running:healthy
    echo "echo $refusal > \"\$STATE/refuse-once-$request\"" > "$STATE/on-stop"
    coolify replace "$IMAGE" "$NEW"
    expect success "stop patch deploy" "refusal: one $refusal ($request) after the stop is asked again"
  done
done
for name in CLIENT_ID CLIENT_SECRET; do
  staging "$A" running:healthy
  declare "$name="
  run_workflow workflow_dispatch "$B"
  unset "$name"
  expect failure "" "refusal: no COOLIFY_ACCESS_$name: stops before the runner" "COOLIFY_ACCESS_$name"
  [ ! -s "$STATE/calls" ] || ko "refusal: no COOLIFY_ACCESS_$name: no call is expected"
done
}

# ---------------------------------------------------------------- the settled reading
settled() {
coolify_state exited
echo '[]' > "$STATE/deployments.json"
coolify wait-settled
expect success "" "settled: an application never deployed is"
for case in "finished 300 0" "finished 299 1" "failed 300 0" "failed 10 1" "skipped 400 0" \
            "cancelled-by-user 3600 0" "cancelled-by-user 3599 1" "queued 90000 1" "in_progress 90000 1" "unknown 90000 1"; do
  read -r state age waits <<<"$case"
  coolify_state running:healthy
  add d-x "$state" "$age"
  echo 'echo "[]" > "$STATE/deployments.json"' > "$STATE/on-sleep"
  coolify wait-settled
  if [ "$status" -eq 0 ] && [ "$(wc -l < "$STATE/sleeps")" -eq "$waits" ]; then ok "settled: '$state' updated $age s ago: $waits wait(s)"
  else ko "settled: '$state' updated $age s ago: $waits wait(s) (exit $status, $(wc -l < "$STATE/sleeps") waits): $out"; fi
done

# The outstanding deployment is on the second page of a listing of 150.
coolify_state running:healthy
jq -c '.[0] as $d | [range(150) | $d + {deployment_uuid: "p-\(.)"}] | .[120].status = "in_progress"' "$STATE/deployments.json" > "$STATE/d.tmp"
mv "$STATE/d.tmp" "$STATE/deployments.json"
coolify replace "$IMAGE" "$NEW"
expect failure "" "settled: a deployment under way on the second page is seen: no stop, no digest" "Deployment p-120 is 'in_progress'"
jq -c 'map(.status = "finished")' "$STATE/deployments.json" > "$STATE/d.tmp"; mv "$STATE/d.tmp" "$STATE/deployments.json"
coolify wait-settled
if [ "$status" -eq 0 ] && [ "$(grep -c '^list$' "$STATE/calls")" -eq 2 ]; then ok "settled: every page is read"; else ko "settled: every page is read: $out"; fi

# Listings that are not Coolify's: refused at once.
for answer in '{"count":1}' '{"deployments":[]}' '{"message":"Unauthenticated."}' '' '<html>'; do
  coolify_state running:healthy
  echo "$answer" > "$STATE/list-answer"
  coolify replace "$IMAGE" "$NEW"
  expect failure "" "settled: the listing '$answer' is not Coolify's: no stop, no digest" "is not Coolify's"
  [ "$(grep -c '^list$' "$STATE/calls")" -eq 1 ] || ko "settled: the listing '$answer': one call is expected"
done
# Listings that cannot be read, or not whole: three readings, then nothing.
for answer in '{"count":101,"deployments":[]}' \
              '{"count":1,"deployments":[{"deployment_uuid":"d"}]}' \
              '{"count":1,"deployments":[{"deployment_uuid":"d","status":"finished"}]}' \
              '{"count":1,"deployments":[{"deployment_uuid":"d","status":"finished","updated_at":"yesterday"}]}'; do
  coolify_state running:healthy
  echo "$answer" > "$STATE/list-answer"
  coolify replace "$IMAGE" "$NEW"
  expect failure "" "settled: the listing '$answer' cannot be read: no stop, no digest" "could not be read three times"
done
coolify_state running:healthy
: > "$STATE/fail-list"
echo 'rm -f "$STATE/fail-list"' > "$STATE/on-sleep"
coolify wait-settled
expect success "" "settled: one failed reading is read again"

}

# ---------------------------------------------------------------- across two runs
two_runs() {
# The first run stops following a deployment that goes on; the second starts.
first_run() {
  coolify_state running:healthy
  : > "$STATE/result"
  coolify replace "$IMAGE" "$NEW"
}
first_run
expect failure "stop patch deploy cancel" "two runs: a deployment not ended in time is asked to be cancelled, and the run fails all the same" "not within 15 minutes"

coolify_state running:healthy
: > "$STATE/result"
echo ': > "$STATE/fail-follow"' > "$STATE/on-deploy"
coolify replace "$IMAGE" "$NEW"
expect failure "stop patch deploy cancel" "two runs: a deployment that cannot be read is asked to be cancelled" "three times in a row"

coolify_state running:healthy
: > "$STATE/result"; : > "$STATE/fail-cancel"
coolify replace "$IMAGE" "$NEW"
expect failure "stop patch deploy cancel" "two runs: a refused cancellation fails the same way" "did not succeed"

third=sha256:$(printf 'c%.0s' {1..64})
for state in queued in_progress; do
  first_run
  set_status d-1 "$state"
  coolify replace "$IMAGE" "$third"
  expect failure "" "two runs: the first run's deployment still '$state': the second changes nothing" "not within 10 minutes"
  points_at "$NEW" && ok "two runs: '$state': the digest is left" || ko "two runs: '$state': the digest is left"

  first_run
  set_status d-1 "$state"
  # It ends one minute later, its container running; the second run waits, stops it and goes on.
  echo 'if [ "$(wc -l < "$STATE/sleeps")" -eq 6 ]; then set_status d-1 finished; echo running:healthy > "$STATE/status"; fi' > "$STATE/on-sleep"
  echo finished > "$STATE/result"
  coolify replace "$IMAGE" "$third"
  expect success "stop patch deploy" "two runs: the first run's deployment '$state' ends: the second waits, stops its container, then deploys"
done

first_run
echo finished > "$STATE/result"
coolify replace "$IMAGE" "$third"
expect failure "" "two runs: a deployment just cancelled is no proof that it ended" "is 'cancelled-by-user' since"

coolify_state running:healthy
echo failed > "$STATE/result"
coolify replace "$IMAGE" "$NEW"
echo finished > "$STATE/result"; echo exited > "$STATE/status"
coolify replace "$IMAGE" "$third"
if [ "$status" -eq 0 ] && [ "$(wc -l < "$STATE/sleeps")" -ge 30 ] && [ "$(changes)" = "patch deploy" ]; then ok "two runs: a deployment just failed is given five minutes, then the next goes on"
else ko "two runs: a deployment just failed is given five minutes, then the next goes on (exit $status): $out"; fi

}

# A deployment that appears between the reading before the stop and the one after it.
two_readings() {
coolify_state running:healthy
echo 'add d-other in_progress' > "$STATE/on-stop"
coolify replace "$IMAGE" "$NEW"
expect failure "stop" "two readings: a deployment that appears after the stop: no digest, no deployment" "nothing is deployed"
points_at "$OLD" && ok "two readings: the digest is left" || ko "two readings: the digest is left"

coolify_state running:healthy
echo 'add d-other in_progress' > "$STATE/on-stop"
echo 'if [ "$(wc -l < "$STATE/sleeps")" -eq 20 ]; then set_status d-other finished; echo running:healthy > "$STATE/status"; fi' > "$STATE/on-sleep"
coolify replace "$IMAGE" "$NEW"
expect failure "stop" "two readings: one that ends there with its container running: no digest, no second instance" "not read as stopped any more"

}

# ---------------------------------------------------------------- the comparison
comparison() {
repo=$work/repo
git init -q -b main "$repo"
commit "$DOCKERFILE" 'FROM sdk AS build
COPY global.json props ./
COPY src/host/ src/host/
FROM aspnet
COPY --from=build /app .' > /dev/null
commit global.json '{}' > /dev/null
base=$(commit src/host/Program.cs one)
# compare <from> <to> <expected first word, or "error"> <label>
compare() {
  local answer code=0
  answer=$(cd "$repo" && bash "$root/$CHANGED" "$1" "$2" 2>&1) || code=$?
  if { [ "$3" = error ] && [ "$code" -ne 0 ] && ! grep -q '^unchanged' <<<"$answer"; } || { [ "$code" -eq 0 ] && [ "${answer%%:*}" = "$3" ]; }; then ok "compare: $4"
  else ko "compare: $4 (exit $code): $answer"; fi
}
compare "$base" "$base" unchanged "the same commit"
other=$(commit docs/readme.md text)
compare "$base" "$other" unchanged "a file the Dockerfile does not copy"
beside=$(commit src/host-tests/Test.cs text)
compare "$other" "$beside" unchanged "a path that only starts like a copied one"
changed=$(commit src/host/Program.cs two)
compare "$base" "$changed" changed "a file under a copied folder"
reverted=$(commit src/host/Program.cs one)
compare "$base" "$reverted" changed "a change then reverted, the two ends equal"
compare "$reverted" "$(commit docs/readme.md more)" unchanged "nothing since the revert"
from=$(g rev-parse HEAD); compare "$from" "$(commit global.json '{ }')" changed "a file copied by name"
from=$(g rev-parse HEAD); compare "$from" "$(commit .dockerignore '*')" changed ".dockerignore"
from=$(g rev-parse HEAD); compare "$from" "$(commit .github/workflows/publish-api-images.yml 'on: x')" changed "the workflow that builds the image"
from=$(g rev-parse HEAD); g rm -q src/host/Program.cs; g commit -q -m removed; compare "$from" "$(g rev-parse HEAD)" changed "a copied file removed"
from=$(g rev-parse HEAD); compare "$from" "$(commit "$DOCKERFILE" 'FROM sdk
COPY src/host/ src/host/')" changed "the Dockerfile itself"
compare "$changed" "$base" error "a commit that is not a descendant"
compare "$base" 0000000000000000000000000000000000000000 error "a commit the clone does not hold"
for form in 'ADD src/ src/' 'COPY ["src/host/", "src/host/"]' 'COPY src/* src/' 'COPY --chown=app src/ src/' 'COPY src/ \' 'RUN true'; do
  from=$(g rev-parse HEAD)
  compare "$from" "$(commit "$DOCKERFILE" "FROM sdk
$form")" error "a Dockerfile it cannot read: $form"
done
if answer=$(bash "$CHANGED" HEAD HEAD 2>&1) && [[ "$answer" =~ the\ ([0-9]+)\ paths ]] && [ "${BASH_REMATCH[1]}" -gt 20 ]; then
  ok "compare: this repository's own Dockerfile is read"
else ko "compare: this repository's own Dockerfile is read: $answer"; fi

}

# ---------------------------------------------------------------- the workflow's steps
# A repository of its own, whose origin/main holds A, then B that changes the image, then C that
# reverts B, then D that touches nothing of the image; the scripts of this one beside it.
repo=$work/delivery
git init -q -b main "$repo"
mkdir -p "$repo/scripts/ci"
cp "$COOLIFY" "$HELPER" "$CHANGED" "$repo/scripts/ci/"
commit "$DOCKERFILE" 'FROM sdk
COPY src/host/ src/host/' > /dev/null
A=$(commit src/host/Program.cs one)
B=$(commit src/host/Program.cs two)
C=$(commit src/host/Program.cs one)
D=$(commit docs/readme.md text)
g update-ref refs/remotes/origin/main HEAD
g checkout -q -b aside "$A"; aside=$(commit docs/aside.md text); g checkout -q main

digest_of() { echo "sha256:${1}000000000000000000000001"; }
# staging <commit> <status>: a Coolify whose identity host is that commit's.
staging() {
  coolify_state "$2"
  echo "sha256-$(digest_of "$1" | cut -d: -f2)" > "$STATE/tag"
}
# run_workflow <event> <commit>: the run steps in order, as Actions runs them; sets status, out.
# The outputs of a step reach the next ones' env as the workflow maps them.
run_workflow() {
  local file code
  : > "$STATE/calls"; : > "$STATE/sleeps"; : > "$STATE/output"; : > "$STATE/docker-run"; : > "$STATE/gh"
  value() { sed -n "s/^$1=//p" "$STATE/output" | tail -1; }
  out= status=0
  for file in "$work/steps"/*.sh; do
    # The three last steps carry the workflow's condition.
    if [[ "$file" == */1[0-2].sh ]] && [ "$(value skip)" = true ]; then continue; fi
    code=0
    out+=$(cd "$repo" && env PATH="$work/bin:$PATH" GITHUB_REF="${REF:-refs/heads/main}" GITHUB_EVENT_NAME="$1" GITHUB_REPOSITORY=owner/repo \
      GITHUB_OUTPUT="$STATE/output" GITHUB_STEP_SUMMARY="$STATE/summary" SHA="$2" \
      IDENTITY_IMAGE="$IMAGE" MIGRATOR_IMAGE=ghcr.io/owner/saas-btp-migrator GH_TOKEN=x \
      MIGRATOR_DIGEST="$(value migrator)" IDENTITY_DIGEST="$(value identity)" \
      CURRENT="$(value current)" CURRENT_IMAGE="$(value image)" CURRENT_TAG="$(value tag)" \
      ConnectionStrings__Migrations="${CONNECTION-Host=db}" \
      COOLIFY_URL=https://coolify.test APP_UUID=app-1 COOLIFY_API_TOKEN=test-token \
      COOLIFY_ACCESS_CLIENT_ID="${CLIENT_ID-test-id.access}" COOLIFY_ACCESS_CLIENT_SECRET="${CLIENT_SECRET-test-secret}" \
      timeout 120 bash --noprofile --norc -eo pipefail "$file" 2>&1)$'\n' || code=$?
    if [ "$code" -ne 0 ]; then status=$code; return; fi
  done
}

steps() {
staging "$A" running:healthy
run_workflow workflow_run "$B"
expect success "runner stop patch deploy" "workflow: an automatic run deploys, after the runner"
points_at "$(digest_of "$B")" && ok "workflow: the commit's digest is deployed" || ko "workflow: the commit's digest is deployed"
if [ "$(cat "$STATE/docker-run")" = "run --rm --env ConnectionStrings__Migrations ghcr.io/owner/saas-btp-migrator@sha256:${B}000000000000000000000002" ]; then
  ok "workflow: the commit's runner, by digest, with no argument after the image"
else ko "workflow: the commit's runner, by digest, with no argument after the image: $(cat "$STATE/docker-run")"; fi
if [ "$(grep -c -- '--signer-workflow owner/repo/.github/workflows/publish-api-images.yml --source-ref refs/heads/main' "$STATE/gh")" -eq 2 ]; then
  ok "workflow: both attestations are verified with the policy"
else ko "workflow: both attestations are verified with the policy: $(cat "$STATE/gh")"; fi

for image in saas-btp-identity saas-btp-migrator; do
  staging "$A" running:healthy
  UNATTESTED=$image; export UNATTESTED
  run_workflow workflow_run "$B"
  unset UNATTESTED
  expect failure "" "workflow: no attestation for $image: nothing is touched" "$image@"
done

staging "$A" running:healthy
export RUNNER_EXIT=3
run_workflow workflow_run "$B"
unset RUNNER_EXIT
expect failure "runner" "workflow: a failing runner leaves the identity host untouched" "The migration runner failed"
staging "$A" running:healthy
CONNECTION=; run_workflow workflow_run "$B"; unset CONNECTION
expect failure "" "workflow: no connection string, no runner"
staging "$A" running:healthy
echo 4.5.0 > "$STATE/version"
run_workflow workflow_dispatch "$B"
expect failure "" "workflow: a Coolify that is too old is refused before the runner"
staging "$A" running:healthy
add d-other in_progress
run_workflow workflow_dispatch "$B"
expect failure "" "workflow: a deployment under way is waited for before the runner" "Staging is left untouched"
staging "$A" running:healthy
REF=refs/heads/aside; run_workflow workflow_dispatch "$B"; unset REF
expect failure "" "workflow: refuses to run from another ref than main"
staging "$A" running:healthy
run_workflow workflow_dispatch "$aside"
expect failure "" "workflow: refuses a commit that is not on main"
staging "$A" running:healthy
run_workflow workflow_dispatch "${B:0:12}"
expect failure "" "workflow: refuses a short SHA"

}

# The ordering rule and the skip.
ordering() {
staging "$B" running:healthy
run_workflow workflow_run "$A"
expect failure "" "ordering: an automatic run never goes back" "is older than"
run_workflow workflow_dispatch "$A"
expect success "runner stop patch deploy" "ordering: a run by hand may"
staging "$A" running:healthy
echo latest > "$STATE/tag"
run_workflow workflow_run "$B"
expect failure "" "ordering: an automatic run stops when the commit staging runs is unknown" "cannot be established"
staging "$aside" running:healthy
run_workflow workflow_run "$B"
expect failure "" "ordering: an automatic run stops when staging runs a commit that is not on main" "is not a commit on main"

staging "$A" running:healthy
run_workflow workflow_run "$C"
expect success "runner stop patch deploy" "ordering: a revert that arrives before what it reverts is deployed"
run_workflow workflow_run "$B"
expect failure "" "ordering: what it reverts is then refused" "is older than"
run_workflow workflow_dispatch "$B"
expect success "runner stop patch deploy" "ordering: and still allowed by hand"

}

skip() {
staging "$C" running:healthy
run_workflow workflow_run "$D"
expect success "" "skip: nothing of the image changed and the host is healthy: no runner, no restart" "::notice::Nothing that makes"
run_workflow workflow_dispatch "$D"
expect success "runner stop patch deploy" "skip: never by hand"
for state in exited exited:unhealthy running:unhealthy running:unknown running; do
  staging "$C" "$state"
  run_workflow workflow_run "$D"
  if [ "$status" -eq 0 ] && [[ "$(changes)" == runner*"patch deploy" ]]; then ok "skip: not when the host is '$state'"
  else ko "skip: not when the host is '$state' (exit $status, changes '$(changes)'): $out"; fi
done
staging "$C" running:healthy
add d-other in_progress
run_workflow workflow_run "$D"
expect failure "" "skip: not while a deployment is under way, and nothing is changed"
staging "$C" running:healthy
echo '{"count":101,"deployments":[]}' > "$STATE/list-answer"
run_workflow workflow_run "$D"
expect failure "" "skip: not on a listing that is not whole, and nothing is changed"

}

# A digest changed without a deployment is not taken for the running one.
unfinished() {
for broken in fail-deploy queue-nothing; do
  staging "$A" running:healthy
  : > "$STATE/$broken"
  run_workflow workflow_run "$C"
  expect failure "runner stop patch deploy" "unfinished: the digest is changed and nothing is deployed ($broken)"
  rm "$STATE/$broken"
  points_at "$(digest_of "$C")" || ko "unfinished: the digest was expected to be changed ($broken)"
  run_workflow workflow_run "$C"
  expect success "runner patch deploy" "unfinished: the next automatic run of the same commit deploys ($broken)"
  staging "$C" exited
  run_workflow workflow_run "$D"
  expect success "runner patch deploy" "unfinished: so does one of a later commit with the same image ($broken)"
done

}

# ---------------------------------------------------------------- the run
# Each section has its own Coolify and repository, so they run side by side; their results are read in
# order. One that ends early is a failure, not fewer passes.
sections=(replacement version refusals settled two_runs two_readings comparison steps ordering skip unfinished)
for section in "${sections[@]}"; do
  (set -e; "$section"; echo "end of section") > "$work/$section.txt" 2>&1 &
done
wait
for section in "${sections[@]}"; do
  grep -v '^end of section$' "$work/$section.txt" || true
  pass=$((pass + $(grep -c '^ok   - ' "$work/$section.txt" || true)))
  fail=$((fail + $(grep -c '^FAIL - ' "$work/$section.txt" || true)))
  [ "$(tail -1 "$work/$section.txt")" = "end of section" ] || ko "$section: stopped before its end"
done

if compgen -G "$work/state-*/no-header" > /dev/null; then ko "every call has the three headers, and no argument holds their values"
else ok "every call has the three headers, and no argument holds their values"; fi
if compgen -G "$work/state-*/overlap" > /dev/null; then ko "no case deploys while the old container is there"
else ok "no case deploys while the old container is there"; fi

echo "deploy-identity-staging.test.sh: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
