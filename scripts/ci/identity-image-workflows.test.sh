#!/usr/bin/env bash
#
# Tests how the image workflows treat the identity host image (ADR-ARCH-065) and the web application
# image (ADR-ARCH-068), from the workflow files themselves; nothing is built, pushed or attested:
# - publish-api-images.yml: either entry is skipped, with a notice, for a commit whose history never
#   held its Dockerfile, goes on for a commit that has it, and fails for a commit whose history held
#   it and that no longer has it, a merge that dropped it included (the step's own script, run in a
#   scratch git repository); a skipped entry runs no later step, and the other entries are not
#   affected; each entry runs every publication step, in order, its tag created only once the pushed
#   digest is attested;
# - deliver-api-staging.yml: the deployment waits for the whole publication;
# - ci-api-images.yml: each of the two images is built, and its non-root and HEALTHCHECK checks
#   refuse a root image and an image without a health check (their scripts, run against a stub of
#   `docker image inspect`), as publish-api-images.yml's do; the web image is also started, and
#   refused unless Docker reports it healthy and Next.js can write to its caches; this test runs
#   there.
# The file keeps the name it had when it covered the identity image only: issue #316 names it.
#
#   bash scripts/ci/identity-image-workflows.test.sh [publish workflow [CI workflow [delivery workflow]]]
#   # from the repository root
#
# Needs bash, git, jq and python3 with PyYAML.

set -euo pipefail

PUBLISH=${1:-.github/workflows/publish-api-images.yml}
CI=${2:-.github/workflows/ci-api-images.yml}
DELIVER=${3:-.github/workflows/deliver-api-staging.yml}
for f in "$PUBLISH" "$CI" "$DELIVER"; do
  [ -f "$f" ] || { echo "no such workflow file: $f" >&2; exit 2; }
done

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

pass=0
fail=0
ok() { echo "ok   - $1"; pass=$((pass + 1)); }
ko() { echo "FAIL - $1"; fail=$((fail + 1)); }

# The workflows' structure. Writes the scripts the behavioural cases below run into $work.
structure=0
python3 -I - "$PUBLISH" "$CI" "$DELIVER" "$work" > "$work/structure.txt" <<'PY' || structure=$?
import re, sys, yaml
publish_file, ci_file, deliver_file, work = sys.argv[1:5]
# The images required only from the commit that added their Dockerfile on.
IMAGES = {"identity": "apps/api/src/hosts/SaasBtp.Identity/Dockerfile", "web": "apps/web/Dockerfile"}

def check(cond, text):
    print(("ok   - " if cond else "FAIL - ") + text)

def load(path):
    return yaml.safe_load(open(path))

# --- publish-api-images.yml
job = load(publish_file)["jobs"]["publish"]
entries = {e["image"]: e for e in job["strategy"]["matrix"]["include"]}
check(set(entries) == {"saas-btp-api", "saas-btp-migrator", "saas-btp-identity", "saas-btp-web"},
      "publish: the matrix publishes the API, runner, identity and web images")
for image, dockerfile in IMAGES.items():
    check(entries.get("saas-btp-" + image, {}).get("dockerfile") == dockerfile,
          "publish: the %s entry builds %s" % (image, dockerfile))
check([i for i, e in entries.items() if e.get("required-from-dockerfile") is True] == ["saas-btp-identity", "saas-btp-web"]
      and all("required-from-dockerfile" not in entries.get(i, {}) for i in ("saas-btp-api", "saas-btp-migrator")),
      "publish: only the identity and web entries may be skipped before their Dockerfile")
check(sorted(i for i, e in entries.items() if e.get("healthcheck") is True) == ["saas-btp-api", "saas-btp-identity", "saas-btp-web"]
      and "healthcheck" not in entries.get("saas-btp-migrator", {}),
      "publish: the API, identity and web images must declare a HEALTHCHECK, the runner image not")
check(job["strategy"].get("fail-fast") is False, "publish: one entry's failure or skip does not cancel the others")

steps = job["steps"]
names = [s.get("name") for s in steps]
def find(name):
    found = [i for i, n in enumerate(names) if n == name]
    check(len(found) == 1, "publish: one step named '%s'" % name)
    return found[0] if found else None

STEP = "Check the image's Dockerfile at the commit"
index = find(STEP)
if index is not None:
    step = steps[index]
    check(step.get("id") == "dockerfile", "publish: the history step's id is 'dockerfile'")
    check(step.get("if") == "matrix.required-from-dockerfile", "publish: the history step runs for the entries the matrix marks only")
    check(index > 0 and names[index - 1] == "Check the commit is on main",
          "publish: the history step runs right after the check that the commit is on main")
    open(work + "/history.sh", "w").write(step["run"])
    skip = "steps.dockerfile.outputs.skip != 'true'"
    # A skipped step sets no output, and a missing output is an empty string, which equals neither
    # 'true' nor 'false': a step conditioned on exactly one of them does not run when the tag check
    # is skipped.
    exact = re.compile(r"steps\.existing\.outputs\.published == '(true|false)'")
    for later in steps[index + 1:]:
        condition = later.get("if", "")
        check(skip in condition or exact.search(condition),
              "publish: '%s' does not run on a skipped entry" % later.get("name"))

# Every entry goes through every publication step: only the history step and the
# HEALTHCHECK check depend on the matrix, and no step depends on the image's name.
by_matrix = sorted(s.get("name") for s in steps if "matrix." in str(s.get("if", "")))
check(by_matrix == sorted([STEP, "Check the image declares a HEALTHCHECK"]),
      "publish: only the history step and the HEALTHCHECK check depend on the matrix")
check(not any("matrix.image" in str(s.get("if", "")) for s in steps),
      "publish: no step is conditioned on the image's name")
hc = find("Check the image declares a HEALTHCHECK")
if hc is not None:
    check("matrix.healthcheck" in steps[hc].get("if", ""), "publish: the HEALTHCHECK check runs for the images the matrix marks")
    open(work + "/publish-healthcheck.sh", "w").write(steps[hc]["run"])
nonroot = find("Check the image runs as a non-root user")
if nonroot is not None:
    open(work + "/publish-nonroot.sh", "w").write(steps[nonroot]["run"])

order = [find(n) for n in ["Build", "Check the image runs as a non-root user",
                           "Check the image declares a HEALTHCHECK", "Push by digest",
                           "Attest the pushed digest", "Tag the attested digest", "Report the digest"]]
check(None not in order and order == sorted(order),
      "publish: build, non-root check, HEALTHCHECK check, push by digest, attest, tag, report, in that order")
if None not in order:
    build, _, _, push, attest, tag, report = (steps[i] for i in order)
    check('--file "$DOCKERFILE"' in build["run"] and "--platform linux/amd64" in build["run"],
          "publish: the build uses the entry's Dockerfile, for linux/amd64")
    check(push.get("id") == "push" and "push-by-digest=true" in push["run"] and '--file "$DOCKERFILE"' in push["run"],
          "publish: the push is by digest, from the entry's Dockerfile")
    w = attest.get("with", {})
    check(attest.get("id") == "attest" and str(attest.get("uses", "")).startswith("actions/attest@")
          and w.get("subject-digest") == "${{ steps.push.outputs.digest }}" and w.get("subject-name") == "${{ env.IMAGE }}",
          "publish: the attestation's subject is the digest this run pushed")
    check("steps.attest.outcome == 'success'" in tag.get("if", "")
          and tag.get("env", {}).get("DIGEST") == "${{ steps.push.outputs.digest }}"
          and '"$IMAGE:sha-$SHA"' in tag["run"],
          "publish: the sha-<SHA> tag is created on the pushed digest only once its attestation succeeded")
    check("steps.push.outputs.digest" in report.get("env", {}).get("EXPECTED", ""),
          "publish: the report fails unless the tag designates the attested digest")
verify = find("Verify the attestation of the published digest")
if verify is not None:
    check("--signer-workflow \"$GITHUB_REPOSITORY/.github/workflows/publish-api-images.yml\"" in steps[verify]["run"],
          "publish: an existing tag is verified against this workflow's attestations")

# --- deliver-api-staging.yml
jobs = load(deliver_file)["jobs"]
check(jobs.get("publish", {}).get("uses") == "./.github/workflows/publish-api-images.yml",
      "deliver: the publish job runs publish-api-images.yml, every entry included")
needs = jobs.get("deploy", {}).get("needs")
check(needs == "publish" or (isinstance(needs, list) and "publish" in needs),
      "deliver: the deployment needs the whole publish job, so any failed entry stops it")

# --- ci-api-images.yml
ci_steps = load(ci_file)["jobs"]["api-images"]["steps"]
ci = {s.get("name"): s for s in ci_steps}
for image, dockerfile in IMAGES.items():
    b = ci.get("Build saas-btp-" + image, {})
    check(b.get("id") == "build-" + image
          and b.get("env", {}).get("DOCKERFILE") == dockerfile
          and "--platform linux/amd64" in b.get("run", "")
          and "steps.builder.outcome == 'success'" in b.get("if", "") and "!cancelled()" in b.get("if", ""),
          "ci: the %s image is built for linux/amd64, even when another image failed" % image)
    checks = [("runs as a non-root user", "nonroot"), ("declares a HEALTHCHECK", "healthcheck")]
    if image == "web":
        checks.append(("starts and becomes healthy", "start"))
    for name, out in checks:
        name = "Check saas-btp-%s %s" % (image, name)
        s = ci.get(name, {})
        check("steps.build-%s.outcome == 'success'" % image in s.get("if", "")
              and s.get("env", {}).get("CANDIDATE") == b.get("env", {}).get("CANDIDATE"),
              "ci: '%s' inspects the %s image this job built" % (name, image))
        if "run" in s:
            open(work + "/ci-%s-%s.sh" % (image, out), "w").write(s["run"])
tests = [s for s in ci_steps if "scripts/ci/identity-image-workflows.test.sh" in s.get("run", "")]
check(len(tests) == 1 and "!cancelled()" in tests[0].get("if", "") and "continue-on-error" not in tests[0],
      "ci: this test runs in the image check, whatever the images' results")
PY
while IFS= read -r line; do
  case "$line" in
    "ok   - "*) pass=$((pass + 1)); echo "$line" ;;
    "FAIL - "*) fail=$((fail + 1)); echo "$line" ;;
  esac
done < "$work/structure.txt"
# A workflow file the checks cannot read ends them early: the checks not run are not passes.
[ "$structure" -eq 0 ] || ko "structure: the checks stopped before their end (exit $structure); see the error above"

# --- The history step, run for each image in a repository whose history covers each case.
# history_cases <image> <its Dockerfile>
history_cases() {
  local image=$1 DOCKERFILE=$2 before with removed merged
  repo="$work/repo-$image"
  git init -q -b main "$repo"
  g() { git -C "$repo" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false "$@"; }
  echo base > "$repo/README"
  g add README; g commit -q -m before
  before=$(g rev-parse HEAD)
  mkdir -p "$repo/$(dirname "$DOCKERFILE")"
  echo 'FROM scratch' > "$repo/$DOCKERFILE"
  g add "$DOCKERFILE"; g commit -q -m with
  with=$(g rev-parse HEAD)
  g rm -q "$DOCKERFILE"; g commit -q -m removed
  removed=$(g rev-parse HEAD)
  # A side branch that added the Dockerfile, merged into a line that never had it, the merge
  # resolving the path to absent: the merge matches its first parent for that path, so git log's
  # default simplification would follow that parent only and miss the side branch.
  g checkout -q -b side "$before"
  mkdir -p "$repo/$(dirname "$DOCKERFILE")"
  echo 'FROM scratch' > "$repo/$DOCKERFILE"
  g add "$DOCKERFILE"; g commit -q -m side-with
  g checkout -q -b line "$before"
  echo other > "$repo/OTHER"
  g add OTHER; g commit -q -m other
  g merge -q --no-ff --no-commit side >/dev/null 2>&1 || true
  g rm -q -f "$DOCKERFILE"
  g commit -q -m merge-dropping-it
  merged=$(g rev-parse HEAD)

  # history <sha>: runs the step as the workflow's bash does; sets status, out, output.
  history() {
    : > "$work/github_output"
    set +e
    out=$(cd "$repo" && SHA="$1" DOCKERFILE="$DOCKERFILE" IMAGE="ghcr.io/owner/saas-btp-$image" \
          GITHUB_OUTPUT="$work/github_output" bash -eo pipefail "$work/history.sh" 2>&1)
    status=$?
    set -e
    output=$(cat "$work/github_output")
  }

  history "$before"
  if [ "$status" -eq 0 ] && [ "$output" = "skip=true" ] && grep -q '^::notice::' <<<"$out"; then
    ok "history: a commit before the Dockerfile skips the $image entry with a notice"
  else ko "history: a commit before the Dockerfile skips the $image entry with a notice (status $status, output '$output'): $out"; fi

  history "$with"
  if [ "$status" -eq 0 ] && [ "$output" = "skip=false" ] && ! grep -q '^::' <<<"$out"; then
    ok "history: a commit with the Dockerfile publishes the $image image"
  else ko "history: a commit with the Dockerfile publishes the $image image (status $status, output '$output'): $out"; fi

  history "$removed"
  if [ "$status" -ne 0 ] && [ -z "$output" ] && grep -q '^::error::' <<<"$out"; then
    ok "history: a commit that removed the $image Dockerfile fails"
  else ko "history: a commit that removed the $image Dockerfile fails (status $status, output '$output'): $out"; fi

  history "$merged"
  if [ "$status" -ne 0 ] && [ -z "$output" ] && grep -q '^::error::' <<<"$out"; then
    ok "history: a merge that dropped the $image Dockerfile of one parent fails"
  else ko "history: a merge that dropped the $image Dockerfile of one parent fails (status $status, output '$output'): $out"; fi
}
if [ -s "$work/history.sh" ]; then
  history_cases identity apps/api/src/hosts/SaasBtp.Identity/Dockerfile
  history_cases web apps/web/Dockerfile
else
  ko "history: no history step script to run"
fi

# --- The image checks, run against a stub of `docker image inspect` that prints $INSPECT.
mkdir "$work/bin"
cat > "$work/bin/docker" <<'SH'
#!/usr/bin/env bash
[ "$1 $2" = "image inspect" ] || { echo "unexpected docker call: $*" >&2; exit 2; }
printf '%s\n' "$INSPECT"
SH
chmod +x "$work/bin/docker"

# image_check <script> <inspect output> <expected exit> <label>
image_check() {
  local script="$work/$1"
  if [ ! -s "$script" ]; then ko "$4: no script to run"; return; fi
  set +e
  out=$(PATH="$work/bin:$PATH" INSPECT="$2" IMAGE=saas-btp-image CANDIDATE=local/saas-btp-image:candidate \
        bash -eo pipefail "$script" 2>&1)
  status=$?
  set -e
  if { [ "$3" -eq 0 ] && [ "$status" -eq 0 ]; } || { [ "$3" -ne 0 ] && [ "$status" -ne 0 ] && grep -q '^::error::' <<<"$out"; }; then
    ok "$4"
  else ko "$4 (status $status): $out"; fi
}

VALID='{"Test":["CMD","dotnet","/probe/SaasBtp.Api.HealthProbe.dll"],"Interval":5000000000,"Timeout":5000000000,"StartPeriod":5000000000,"Retries":10}'
for script in ci-identity-healthcheck.sh ci-web-healthcheck.sh publish-healthcheck.sh; do
  image_check "$script" "$VALID" 0 "$script: an image with the probe's HEALTHCHECK passes"
  image_check "$script" 'null' 1 "$script: an image without a HEALTHCHECK fails"
  image_check "$script" '{"Test":["NONE"]}' 1 "$script: an image with HEALTHCHECK NONE fails"
  image_check "$script" '{"Test":[]}' 1 "$script: an image with an empty HEALTHCHECK fails"
done
for script in ci-identity-nonroot.sh ci-web-nonroot.sh publish-nonroot.sh; do
  image_check "$script" '1654' 0 "$script: an image running as the app user passes"
  image_check "$script" 'node' 0 "$script: an image running as the node user passes"
  image_check "$script" '' 1 "$script: an image with no USER fails"
  image_check "$script" 'root' 1 "$script: an image running as root fails"
  image_check "$script" '0:0' 1 "$script: an image running as uid 0 fails"
done

# --- The web image's start, run against a stub of docker whose container reports the given health
# statuses in turn, the last one for good; sleep is stubbed, so nothing waits.
cat > "$work/bin/docker" <<'SH'
#!/usr/bin/env bash
echo "$*" >> "$CALLS"
case "$1" in
  inspect)
    n=$(grep -c '^inspect' "$CALLS")
    read -ra statuses <<<"$STATUSES"
    echo "${statuses[n-1]:-${statuses[-1]}}" ;;
  logs) echo "the server's log" ;;
  exec) [ -z "${READ_ONLY:-}" ] || [[ "$*" != *" test -w "* ]] || exit 1 ;;
esac
SH
printf '#!/usr/bin/env bash\n' > "$work/bin/sleep"
chmod +x "$work/bin/sleep"

# start_check <statuses> <expected exit> <label>
start_check() {
  local script="$work/ci-web-start.sh"
  if [ ! -s "$script" ]; then ko "$3: no script to run"; return; fi
  : > "$work/calls"
  set +e
  out=$(PATH="$work/bin:$PATH" CALLS="$work/calls" STATUSES="$1" IMAGE=saas-btp-web CANDIDATE=local/saas-btp-web:candidate \
        timeout 20 bash -eo pipefail "$script" 2>&1)
  status=$?
  set -e
  if [ "$2" -eq 0 ] && [ "$status" -eq 0 ] && grep -q '^run .*local/saas-btp-web:candidate$' "$work/calls"; then ok "$3"
  elif [ "$2" -ne 0 ] && [ "$status" -eq 1 ] && grep -q '^::error::' <<<"$out" && grep -q "the server's log" <<<"$out"; then ok "$3"
  else ko "$3 (status $status): $out"; fi
}
start_check 'starting starting healthy' 0 "start: a web container that becomes healthy passes"
start_check 'starting unhealthy' 1 "start: an unhealthy web container, or one that exited, fails with its log"
start_check 'starting' 1 "start: a web container that never becomes healthy fails with its log"
READ_ONLY=1 start_check 'healthy' 1 "start: a web container that cannot write where Next.js does fails"

echo "identity-image-workflows.test.sh: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
