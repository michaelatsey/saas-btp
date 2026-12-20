#!/usr/bin/env bash
#
# Tests scripts/ci/docker-lock.sh (issue #442): the machine-wide lock the developer agents' Docker
# work runs behind. Every lock file and stub lives under mktemp -d; nothing reaches Docker.
#
#   bash scripts/ci/docker-lock.test.sh   # from the repository root

set -euo pipefail

LOCK_SH="$PWD/scripts/ci/docker-lock.sh"
TEST_API="$PWD/scripts/ci/test-api.sh"
command -v flock > /dev/null || { echo "flock is required to run these tests" >&2; exit 2; }

work=$(mktemp -d)
trap 'kill $(jobs -p) 2> /dev/null || true; rm -rf "$work"' EXIT
export SAAS_BTP_DOCKER_LOCK="$work/docker.lock"
export RUN_LOG_DIR="$work/runs"   # where the script records each workload (issue #494)
pass=0; fail=0

expect() { # name expected-exit actual-exit
  if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass + 1))
  else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail + 1)); fi
}
ok() { # name condition
  if eval "$2"; then echo "PASS $1"; pass=$((pass + 1)); else echo "FAIL $1"; fail=$((fail + 1)); fi
}
run() { local rc=0; bash "$LOCK_SH" "$@" > "$work/out" 2>&1 || rc=$?; echo "$rc"; }

# 1. the command runs, and its exit code is the script's
expect "command succeeds" 0 "$(run true)"
expect "command fails with 3" 3 "$(run bash -c 'exit 3')"

# 2. the command runs while the lock is held
expect "lock held during the command" 0 "$(run bash -c '! flock -n "$SAAS_BTP_DOCKER_LOCK" true')"

# 3. two runs started at once never overlap
log="$work/order.log"; : > "$log"
step='echo "start $0" >> "$1"; sleep 1; echo "end $0" >> "$1"'
bash "$LOCK_SH" bash -c "$step" A "$log" > "$work/a.out" 2>&1 &
pa=$!
sleep 0.2
bash "$LOCK_SH" bash -c "$step" B "$log" > "$work/b.out" 2>&1 &
pb=$!
wait "$pa" "$pb" || true
ok "the two runs are serialized" '[ "$(cut -c1-3 "$log" | paste -sd, -)" = "sta,end,sta,end" ] && [ "$(sed -n 1p "$log" | cut -d" " -f2)" = "$(sed -n 2p "$log" | cut -d" " -f2)" ]'
ok "the second run named the first as holder" 'grep -qF "docker-lock: waiting for the Docker lock" "$work/b.out" && grep -qF "pid" "$work/b.out"'

# 4. past the wait bound: 75, the command not run, the holder named (a lock file of its own)
export SAAS_BTP_DOCKER_LOCK="$work/bound.lock"
flock "$SAAS_BTP_DOCKER_LOCK" sleep 5 &
holder=$!
printf 'pid %s, %s, since %s\n' "$holder" "$work/other-workspace" "2026-12-14T21:00:00Z" > "$SAAS_BTP_DOCKER_LOCK.holder"
sleep 0.3
rm -f "$work/ran"
rc=0; SAAS_BTP_DOCKER_LOCK_WAIT=1 bash "$LOCK_SH" touch "$work/ran" > "$work/out" 2>&1 || rc=$?
expect "wait bound reached" 75 "$rc"
ok "the command did not run" '[ ! -e "$work/ran" ]'
ok "the holder is named" 'grep -qF "$work/other-workspace" "$work/out"'
pkill -P "$holder" 2> /dev/null || true; kill "$holder" 2> /dev/null || true; wait "$holder" 2> /dev/null || true

# 5 and 6 each take a lock file of their own
export SAAS_BTP_DOCKER_LOCK="$work/background.lock"

# 5. a background process the command leaves does not keep the lock
expect "command leaving a background process" 0 "$(run bash -c 'sleep 5 > /dev/null 2>&1 &')"
start=$(date +%s)
expect "next run takes the lock at once" 0 "$(SAAS_BTP_DOCKER_LOCK_WAIT=2 run true)"
ok "it did not wait for the background process" '[ $(( $(date +%s) - start )) -lt 2 ]'

# 6. test-api.sh runs dotnet test under the lock, after its docker check
export SAAS_BTP_DOCKER_LOCK="$work/api.lock"
mkdir "$work/bin"
printf '#!/usr/bin/env bash\nexit 0\n' > "$work/bin/docker"
printf '#!/usr/bin/env bash\nif flock -n "$SAAS_BTP_DOCKER_LOCK" true; then echo "dotnet: lock free"; exit 9; fi\necho "dotnet: under the lock: $*"\n' > "$work/bin/dotnet"
chmod +x "$work/bin/docker" "$work/bin/dotnet"
rc=0; PATH="$work/bin:$PATH" bash "$TEST_API" --solution SaasBtp.slnx > "$work/api.out" 2>&1 || rc=$?
expect "test-api.sh under the lock" 0 "$rc"
ok "dotnet test got its arguments under the lock" 'grep -qF "dotnet: under the lock: test --solution SaasBtp.slnx" "$work/api.out"'

# 7. usage: no command -> 2
expect "no command" 2 "$(run)"

# 8. each workload leaves one line: when, seconds waited and held, exit code, command (issue #494)
export SAAS_BTP_DOCKER_LOCK="$work/record.lock"
rm -rf "$RUN_LOG_DIR"
before=$(date +%s)
expect "a recorded workload" 3 "$(run bash -c 'sleep 1; exit 3')"
rec="$RUN_LOG_DIR/docker-lock.jsonl"
ok "one line recorded" '[ "$(wc -l < "$rec")" = 1 ]'
ok "the line: command, exit, held at least 1 s, no wait" '[ "$(jq -r "[.command,.exit,(.held_s>=1),.waited_s]|join(\" \")" "$rec")" = "bash 3 true 0" ]'
ok "the line: started when the script started" '[ "$(jq -r ".at_epoch >= $before" "$rec")" = true ]'
flock "$SAAS_BTP_DOCKER_LOCK" sleep 2 &
holder=$!; sleep 0.3
expect "a workload that waited" 0 "$(run true)"
wait "$holder" 2> /dev/null || true
ok "the wait is recorded" '[ "$(tail -1 "$rec" | jq -r ".waited_s >= 1")" = true ]'
# 9. a log that cannot be written never changes the exit code, nor stops the command
rm -rf "$RUN_LOG_DIR"; printf 'not a directory\n' > "$RUN_LOG_DIR"
expect "unwritable log" 4 "$(run bash -c 'exit 4')"
rm -f "$RUN_LOG_DIR"
# 10. outside a git work tree and without RUN_LOG_DIR, nothing is recorded and the command runs
mkdir -p "$work/nogit"
rc=0; ( cd "$work/nogit" && env -u RUN_LOG_DIR GIT_CEILING_DIRECTORIES="$work" bash "$LOCK_SH" true ) > "$work/out" 2>&1 || rc=$?
expect "outside a work tree" 0 "$rc"
ok "outside a work tree: no log" '[ ! -e "$work/nogit/.claude" ]'

# 11. a targeted workload passes the full workloads queued before it, never the one holding (#495)
export SAAS_BTP_DOCKER_LOCK="$work/priority.lock"
order="$work/priority.order"; : > "$order"
flock "$SAAS_BTP_DOCKER_LOCK" sleep 2 &
holder=$!; sleep 0.3
note='echo "$0" >> "$1"'
SAAS_BTP_DOCKER_LOCK_CLASS=full bash "$LOCK_SH" bash -c "$note" full-1 "$order" > "$work/f1.out" 2>&1 &
f1=$!; sleep 0.3
SAAS_BTP_DOCKER_LOCK_CLASS=full bash "$LOCK_SH" bash -c "$note" full-2 "$order" > "$work/f2.out" 2>&1 &
f2=$!; sleep 0.3
SAAS_BTP_DOCKER_LOCK_CLASS=targeted bash "$LOCK_SH" bash -c "$note" targeted "$order" > "$work/t.out" 2>&1 &
t=$!
wait "$holder" "$f1" "$f2" "$t" 2> /dev/null || true
ok "the targeted workload ran first once the holder ended" '[ "$(sed -n 1p "$order")" = targeted ] && [ "$(wc -l < "$order")" = 3 ]'
ok "the class is recorded" '[ "$(tail -3 "$RUN_LOG_DIR/docker-lock.jsonl" | jq -r .class | sort | paste -sd, -)" = "full,full,targeted" ]'
ok "no waiter mark left behind" '[ -z "$(ls -A "$SAAS_BTP_DOCKER_LOCK.targeted.d" 2> /dev/null)" ]'

# 12. a full workload still stops at the wait bound
export SAAS_BTP_DOCKER_LOCK="$work/fullbound.lock"
flock "$SAAS_BTP_DOCKER_LOCK" sleep 4 &
holder=$!; sleep 0.3
start=$(date +%s)
rc=0; SAAS_BTP_DOCKER_LOCK_CLASS=full SAAS_BTP_DOCKER_LOCK_WAIT=1 bash "$LOCK_SH" true > "$work/out" 2>&1 || rc=$?
expect "full workload past the bound" 75 "$rc"
ok "it stopped near the bound" '[ $(( $(date +%s) - start )) -lt 3 ]'
kill "$holder" 2> /dev/null || true; wait "$holder" 2> /dev/null || true

# 13. an unknown class is refused
expect "unknown class" 2 "$(SAAS_BTP_DOCKER_LOCK_CLASS=urgent run true)"

# 15. a full workload does not take a freed lock while a targeted workload is marked waiting,
#     and takes it once the mark's process is gone (found by a mutation of the polling loop)
export SAAS_BTP_DOCKER_LOCK="$work/marked.lock"
flock "$SAAS_BTP_DOCKER_LOCK" sleep 1 &
holder=$!
sleep 3 &
waiter=$!
mkdir -p "$SAAS_BTP_DOCKER_LOCK.targeted.d"; : > "$SAAS_BTP_DOCKER_LOCK.targeted.d/$waiter"
sleep 0.3
start=$(date +%s)
rc=0; SAAS_BTP_DOCKER_LOCK_CLASS=full SAAS_BTP_DOCKER_LOCK_WAIT=10 bash "$LOCK_SH" true > "$work/out" 2>&1 || rc=$?
elapsed=$(( $(date +%s) - start ))
expect "full workload behind a marked waiter" 0 "$rc"
ok "it waited for the marked waiter, not only the holder" '[ "$elapsed" -ge 2 ]'
ok "the gone waiter's mark was dropped" '[ ! -e "$SAAS_BTP_DOCKER_LOCK.targeted.d/$waiter" ]'
wait "$holder" "$waiter" 2> /dev/null || true

# 14. test-api.sh decides the class from its arguments, whatever the caller set
export SAAS_BTP_DOCKER_LOCK="$work/class.lock"
api_class() { # args... -> the class of the line test-api.sh left
  PATH="$work/bin:$PATH" SAAS_BTP_DOCKER_LOCK_CLASS="${CALLER_CLASS:-}" bash "$TEST_API" "$@" > "$work/api.out" 2>&1 || true
  tail -1 "$RUN_LOG_DIR/docker-lock.jsonl" | jq -r .class
}
ok "test-api.sh --solution: full" '[ "$(api_class --solution SaasBtp.slnx)" = full ]'
ok "test-api.sh --project: targeted" '[ "$(api_class --project a/b.csproj -c Release)" = targeted ]'
ok "test-api.sh --project=: targeted" '[ "$(api_class --project=a/b.csproj)" = targeted ]'
ok "test-api.sh --solution and --project: full" '[ "$(api_class --solution S.slnx --project a/b.csproj)" = full ]'
ok "test-api.sh: a caller's class is ignored" '[ "$(CALLER_CLASS=targeted api_class --solution SaasBtp.slnx)" = full ]'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
