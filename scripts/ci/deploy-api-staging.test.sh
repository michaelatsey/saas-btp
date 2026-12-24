#!/usr/bin/env bash
#
# Tests the Coolify calls of the API's deployment to staging, through Cloudflare Access (issue #524);
# nothing is deployed and only a server on 127.0.0.1 is reached:
# - the steps of deploy-api-staging.yml from its first Coolify call on, run in the workflow's order as its
#   bash does, with the real curl against a local server that stands for Access and Coolify, and stubs of
#   docker and sleep: the headers on every call, the refusals of Access and of Coolify, the settings;
# - the structure of that workflow, of its call by deliver-api-staging.yml, and of its secrets.
#
#   bash scripts/ci/deploy-api-staging.test.sh   # from the repository root
#
# Needs bash, curl, git, jq and python3 with PyYAML.

set -euo pipefail

WORKFLOW=.github/workflows/deploy-api-staging.yml
DELIVER=.github/workflows/deliver-api-staging.yml
CI=.github/workflows/ci-api-images.yml
HELPER=scripts/ci/coolify-api.sh
for f in "$WORKFLOW" "$DELIVER" "$CI"; do
  [ -f "$f" ] || { echo "no such file: $f" >&2; exit 2; }
done

work=$(mktemp -d)
server=
trap '[ -z "$server" ] || kill "$server" 2>/dev/null || true; rm -rf "$work"' EXIT

pass=0
fail=0
ok() { echo "ok   - $1"; pass=$((pass + 1)); }
ko() { echo "FAIL - $1"; fail=$((fail + 1)); }

# ---------------------------------------------------------------- the workflows' structure
structure=0
mkdir "$work/steps"
python3 -I - "$WORKFLOW" "$DELIVER" "$CI" "$work/steps" > "$work/structure.txt" <<'PY' || structure=$?
import re, sys, yaml
workflow, deliver, ci, out = sys.argv[1:5]
def check(cond, text):
    print(("ok   - " if cond else "FAIL - ") + text)
def load(path):
    d = yaml.safe_load(open(path))
    return d, d.get("on", d.get(True))

SECRETS = ["DOPPLER_MIGRATOR_TOKEN", "COOLIFY_API_TOKEN", "COOLIFY_ACCESS_CLIENT_ID", "COOLIFY_ACCESS_CLIENT_SECRET"]
COOLIFY = {n: "${{ secrets.%s }}" % n for n in SECRETS[1:]}
d, on = load(workflow)
check(on["workflow_call"]["secrets"] == {n: {"required": True} for n in SECRETS}, "workflow: the four secrets are required of a caller")
steps = d["jobs"]["deploy"]["steps"]
names = [s["name"] for s in steps]
calling = [s for s in steps if "$COOLIFY_URL/api" in s.get("run", "")]
check([s["name"] for s in calling] == ["Check the Coolify settings and read the API application", "Point the API application at the new digest",
                                       "Deploy the API and wait for Coolify"], "workflow: three steps call Coolify")
check(all({k: v for k, v in s["env"].items() if k in COOLIFY} == COOLIFY for s in calling), "workflow: each has the API token and the service token")
check(not any("secrets.COOLIFY" in str(s) for s in steps if s not in calling), "workflow: no other step has them")
check(not any(re.search(r"\bcurl\b", s.get("run", "")) for s in steps), "workflow: Coolify is called through coolify-api.sh only")
check(not any("${{" in s.get("run", "") for s in steps), "workflow: no expression is interpolated into a script")
first = names.index(calling[0]["name"])
check(first < names.index("Apply the ordering rule") < names.index("Run the migration runner") < names.index(calling[1]["name"]),
      "workflow: the settings and the first call come before the ordering rule and the runner")
checkout = next(s for s in steps if s["name"] == "Check out the repository")
check(names.index(checkout["name"]) < first and "ref" not in checkout["with"], "workflow: main's own script, whatever commit is deployed")
for i, s in enumerate(steps[first:]):
    if "run" in s:
        open("%s/%02d.sh" % (out, i), "w").write(s["run"])

jobs = load(deliver)[0]["jobs"]
for job in ("deploy", "deploy-identity"):
    check(jobs[job]["secrets"] == {n: "${{ secrets.%s }}" % n for n in SECRETS}, "deliver: %s receives the four secrets by name" % job)

tests = [x for x in load(ci)[0]["jobs"]["api-images"]["steps"] if "scripts/ci/deploy-api-staging.test.sh" in x.get("run", "")]
check(len(tests) == 1 and tests[0].get("if") == "${{ !cancelled() }}", "ci: this test runs on every pull request")
PY
while IFS= read -r line; do
  case "$line" in
    "ok   - "*) pass=$((pass + 1)); echo "$line" ;;
    "FAIL - "*) fail=$((fail + 1)); echo "$line" ;;
  esac
done < "$work/structure.txt"
[ "$structure" -eq 0 ] || ko "structure: the checks stopped before their end (exit $structure); see the error above"

# ---------------------------------------------------------------- Access and Coolify
# The state is the directory that $work/current names. Every request is written to its file requests, as
# "<kind> <headers>", headers being "all" when the three are there with their values. A file answer-<kind>
# names the answer to give instead of Coolify's own, and answer-<kind>-<n> the one to give to the nth such request only.
TOKEN='7|test-token' ID=test-id.access SECRET=test-secret
cat > "$work/server.py" <<'PY'
import http.server, json, os, sys
work, token, client, secret = sys.argv[1:5]
APP = "/api/v1/applications/app-1"
HTML = ("text/html", "<!DOCTYPE html><html>a page</html>")
ECHO = " ".join([token, client, secret])
ANSWERS = {
    "access-401": (401, *HTML), "access-403": (403, *HTML), "html-200": (200, *HTML), "html-502": (502, *HTML),
    "access-302": (302, *HTML, "https://team.cloudflareaccess.com/cdn-cgi/access/login/coolify.test?meta=signed-value"),
    "other-302": (302, *HTML, "https://elsewhere.test/cloudflareaccess.com?meta=signed-value"),
    "coolify-401": (401, "application/json", '{"message":"Unauthenticated."}'),
    "coolify-403": (403, "application/json", '{"message":"Missing required permissions: write"}'),
    "coolify-500": (500, "application/json", '{"message":"Server Error"}'),
    "empty-200": (200, "text/html", ""),
    "json-200": (200, "application/json", '{"status":"ok"}'),
    "other-app-200": (200, "application/json", '{"uuid":"app-2","status":"running:healthy"}'),
    "version-200": (200, "text/html", "4.7.13"),
    "echo-401": (401, "application/json", json.dumps({"message": "refused " + ECHO})),
    "echo-422": (422, "application/json", json.dumps({"message": "Validation failed.", "errors": {"tag": [ECHO]}, "headers": ECHO})),
    "echo-502": (502, "text/plain", ECHO),
}
class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def handle_any(self):
        state = open(work + "/current").read().strip()
        path = lambda n: os.path.join(state, n)
        body = self.rfile.read(int(self.headers.get("Content-Length") or 0))
        kind = {("GET", APP): "read", ("PATCH", APP): "patch", ("POST", "/api/v1/deploy?uuid=app-1"): "deploy",
                ("GET", "/api/v1/deployments/d-1"): "follow"}.get((self.command, self.path), "unexpected")
        sent = (self.headers.get("Authorization"), self.headers.get("CF-Access-Client-Id"), self.headers.get("CF-Access-Client-Secret"))
        with open(path("requests"), "a") as f:
            f.write(kind + (" all\n" if sent == ("Bearer " + token, client, secret) else " missing\n"))
        seen = open(path("requests")).read().count(kind + " ")
        nth = path("answer-%s-%d" % (kind, seen))
        if os.path.exists(nth):
            status, ctype, text, *rest = ANSWERS[open(nth).read().strip()]
            return self.send(status, ctype, text, rest[0] if rest else None)
        if os.path.exists(path("answer-" + kind)):
            # "<answer> [times]": Coolify's own answer comes back after that many.
            name, *times = open(path("answer-" + kind)).read().split()
            if not times or seen <= int(times[0]):
                status, ctype, text, *rest = ANSWERS[name]
                return self.send(status, ctype, text, rest[0] if rest else None)
        app = json.load(open(path("app.json")))
        if kind == "patch":
            app.update(json.loads(body)); json.dump(app, open(path("app.json"), "w"))
            return self.send(200, "application/json", '{"uuid":"app-1"}')
        text = {"read": json.dumps(app), "deploy": '{"deployments":[{"message":"Application deployment queued.","deployment_uuid":"d-1"}]}',
                "follow": json.dumps({"deployment_uuid": "d-1", "status": "finished" if seen > 1 else "in_progress"})}.get(kind)
        self.send(200 if text else 404, "application/json", text or '{"message":"Not found."}')
    def send(self, status, ctype, text, location=None):
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        if location: self.send_header("Location", location)
        self.send_header("Content-Length", str(len(text.encode())))
        self.end_headers()
        self.wfile.write(text.encode())
    do_GET = do_POST = do_PATCH = handle_any
s = http.server.HTTPServer(("127.0.0.1", 0), Handler)
open(work + "/port.tmp", "w").write(str(s.server_port))
os.rename(work + "/port.tmp", work + "/port")
s.serve_forever()
PY
python3 -I "$work/server.py" "$work" "$TOKEN" "$ID" "$SECRET" &
server=$!
for _ in {1..100}; do [ ! -e "$work/port" ] || break; sleep 0.1; done
[ -e "$work/port" ] || { echo "the local server did not start" >&2; exit 2; }

# ---------------------------------------------------------------- the stubs
mkdir "$work/bin"
# The real curl, its arguments recorded, sent to the local server.
cat > "$work/bin/curl" <<SH
#!/usr/bin/env bash
printf '%s\n' "\$@" >> "\$STATE/arguments"
exec env no_proxy=127.0.0.1 "$(command -v curl)" "\${@/#https:\/\/coolify.test/http://127.0.0.1:$(cat "$work/port")}"
SH
cat > "$work/bin/sleep" <<'SH'
#!/usr/bin/env bash
echo sleep >> "$STATE/sleeps"
SH
cat > "$work/bin/docker" <<'SH'
#!/usr/bin/env bash
case "$1" in
  run) echo runner >> "$STATE/requests" ;;
  buildx) digest=${4##*@sha256:}; echo "{\"org.opencontainers.image.revision\":\"${digest:0:40}\"}" ;;
esac
SH
chmod +x "$work/bin/"*

# A repository whose origin/main holds one commit, and this one's script.
repo=$work/repo
mkdir -p "$repo/scripts/ci"
[ ! -f "$HELPER" ] || cp "$HELPER" "$repo/scripts/ci/"
git init -q -b main "$repo"
git -C "$repo" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false commit -q --allow-empty -m one
git -C "$repo" update-ref refs/remotes/origin/main HEAD
SHA=$(git -C "$repo" rev-parse HEAD)
IMAGE=ghcr.io/owner/saas-btp-api

n=0
# staging: a new Coolify whose API application runs an image of the commit.
staging() {
  n=$((n + 1))
  STATE=$work/state-$n
  mkdir "$STATE"
  export STATE
  echo "$STATE" > "$work/current"
  : > "$STATE/requests"; : > "$STATE/arguments"; : > "$STATE/sleeps"; : > "$STATE/output"
  jq -n --arg n "$IMAGE" --arg t "sha256-${SHA}000000000000000000000001" \
    '{uuid: "app-1", docker_registry_image_name: $n, docker_registry_image_tag: $t, status: "running:healthy"}' > "$STATE/app.json"
}
# run_workflow <event> [NAME=value ...]: the run steps in order, as Actions runs them; sets status, out.
run_workflow() {
  local event=$1 file code
  shift
  value() { sed -n "s/^$1=//p" "$STATE/output" | tail -1; }
  out= status=0
  for file in "$work/steps"/*.sh; do
    code=0
    out+=$(cd "$repo" && env PATH="$work/bin:$PATH" GITHUB_EVENT_NAME="$event" GITHUB_OUTPUT="$STATE/output" GITHUB_STEP_SUMMARY="$STATE/summary" \
      SHA="$SHA" API_IMAGE="$IMAGE" MIGRATOR_IMAGE=ghcr.io/owner/saas-btp-migrator MIGRATOR_DIGEST=sha256:0 \
      API_DIGEST="sha256:${SHA}000000000000000000000002" CURRENT_IMAGE="$(value image)" CURRENT_TAG="$(value tag)" \
      ConnectionStrings__Migrations=Host=db COOLIFY_URL=https://coolify.test APP_UUID=app-1 \
      COOLIFY_API_TOKEN="$TOKEN" COOLIFY_ACCESS_CLIENT_ID="$ID" COOLIFY_ACCESS_CLIENT_SECRET="$SECRET" "$@" \
      timeout 60 bash --noprofile --norc -eo pipefail "$file" 2>&1)$'\n' || code=$?
    if [ "$code" -ne 0 ]; then status=$code; return; fi
  done
}
# expect <success|failure> <requests> <label> [text of an ::error:: line ...]: the outcome, what was asked in
# order, the three headers on every request, and no credential in the output nor in curl's arguments.
expect() {
  local got=failure want=$1 requests=$2 label=$3 text errors
  shift 3
  [ "$status" -ne 0 ] || got=success
  errors=$(grep '^::error::' <<<"$out" || true)
  if [ "$got" != "$want" ] || [ "$(cut -d' ' -f1 "$STATE/requests" | tr '\n' ' ' | sed 's/ $//')" != "$requests" ]; then
    ko "$label (exit $status, requests '$(tr '\n' ' ' < "$STATE/requests")'): $out"; return
  fi
  if grep -q ' missing$' "$STATE/requests"; then ko "$label: a request without the three headers"; return; fi
  if grep -qE 'test-(token|id|secret)|signed-value' <<<"$out"; then ko "$label: a value in the output: $out"; return; fi
  if grep -qE 'test-(token|id|secret)' "$STATE/arguments"; then ko "$label: a value in curl's arguments"; return; fi
  for text in "$@"; do
    grep -qF -- "$text" <<<"$errors" || { ko "$label: no error says '$text': $out"; return; }
  done
  ok "$label"
}
ALL="read runner patch deploy follow follow read"

# ---------------------------------------------------------------- a deployment
for event in workflow_run workflow_dispatch; do
  staging
  run_workflow "$event"
  expect success "$ALL" "$event: deploys, the three headers on every call and never in curl's arguments"
done

# ---------------------------------------------------------------- the settings
for name in COOLIFY_API_TOKEN COOLIFY_ACCESS_CLIENT_ID COOLIFY_ACCESS_CLIENT_SECRET; do
  for value in '' $'test-secret\n' 'test-secret"' 'test secret' 'test-secret\'; do
    staging
    run_workflow workflow_dispatch "$name=$value"
    expect failure "" "settings: $name as $(printf %q "$value"): stops before any request" "$name"
  done
done
for value in '' http://coolify.test https://coolify.test/; do
  staging
  run_workflow workflow_dispatch "COOLIFY_URL=$value"
  expect failure "" "settings: COOLIFY_URL as '$value': stops before any request" COOLIFY_URL
done
staging
run_workflow workflow_dispatch APP_UUID=
expect failure "" "settings: no application uuid: stops before any request" COOLIFY_API_APPLICATION_UUID

# ---------------------------------------------------------------- the refusals
# What each answer's error says. Access's name the service token, Coolify's the API token.
says() {
  case "$1" in
    access-*) texts=("Cloudflare Access refused" COOLIFY_ACCESS_CLIENT_ID COOLIFY_ACCESS_CLIENT_SECRET) ;;
    coolify-40* | echo-401) texts=("Coolify refused" COOLIFY_API_TOKEN) ;;
    other-302) texts=("redirection" COOLIFY_URL) ;;
    *-200) texts=("not Coolify's" COOLIFY_URL) ;;
  esac
}
for answer in access-401 access-403 access-302 coolify-401 coolify-403 echo-401 other-302 html-200 empty-200 json-200 other-app-200 version-200; do
  says "$answer"
  for event in workflow_run workflow_dispatch; do
    staging
    echo "$answer" > "$STATE/answer-read"
    run_workflow "$event"
    expect failure "read" "refusal: $answer to the first call, $event: no runner" "${texts[@]}"
    case "$answer" in
      access-*) ! grep -qF "Coolify refused" <<<"$out" || ko "refusal: $answer is not Coolify's" ;;
      coolify-*) ! grep -qF "Access refused" <<<"$out" || ko "refusal: $answer is not Access's" ;;
    esac
  done
  [ "$answer" != other-app-200 ] || continue
  staging
  echo "$answer" > "$STATE/answer-patch"
  run_workflow workflow_run
  expect failure "read runner patch" "refusal: $answer to the new digest: nothing is deployed" "${texts[@]}"
  staging
  echo "$answer" > "$STATE/answer-deploy"
  run_workflow workflow_run
  expect failure "read runner patch deploy" "refusal: $answer to the deployment request" "${texts[@]}"
done

# ---------------------------------------------------------------- the other failures
for answer in coolify-500 html-502 echo-422 echo-502; do
  staging
  echo "$answer" > "$STATE/answer-read"
  run_workflow workflow_dispatch
  expect failure "read" "failure: $answer to the first call: no runner, and no value in the log" "The API application could not be read"
  grep -q "HTTP ${answer#*-}" <<<"$out" || ko "failure: $answer: the status is expected in the log: $out"
  if [[ "$answer" == *-502 ]]; then
    grep -qF "(HTTP 502): the answer is not Coolify's, check COOLIFY_URL" <<<"$out" || ko "failure: $answer: the log says that it is not Coolify's: $out"
  fi
done
staging
echo echo-422 > "$STATE/answer-patch"
run_workflow workflow_run
expect failure "read runner patch" "failure: a refused digest is not deployed" "Coolify did not take the new image"
grep -qF 'Validation failed.' <<<"$out" && ok "failure: Coolify's own message is shown" || ko "failure: Coolify's own message is shown: $out"
staging
run_workflow workflow_dispatch COOLIFY_URL=https://127.0.0.1:1
expect failure "" "failure: a Coolify that cannot be reached" "The API application could not be read"

staging
echo coolify-500 > "$STATE/answer-deploy"
run_workflow workflow_run
expect failure "read runner patch deploy" "failure: a deployment request that fails" "Coolify did not take the deployment request"

staging
echo "html-502 2" > "$STATE/answer-follow"
run_workflow workflow_run
expect success "read runner patch deploy follow follow follow read" "status: two failed readings are read again"
for answer in html-502 access-401 json-200; do
  staging
  echo "$answer" > "$STATE/answer-follow"
  run_workflow workflow_run
  expect failure "read runner patch deploy follow follow follow" "status: $answer three times in a row fails" "three times in a row"
done

# The last reading, once the deployment has finished: its own error line, whatever Access or Coolify answers.
for answer in coolify-500 html-502 access-401 coolify-401 json-200; do
  staging
  echo "$answer" > "$STATE/answer-read-2"
  run_workflow workflow_run
  expect failure "$ALL" "last reading: $answer fails with its own error" "The API application could not be read once its deployment had finished"
done

echo "deploy-api-staging.test.sh: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
