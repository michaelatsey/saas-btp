#!/usr/bin/env bash
#
# Runs a command behind a lock common to every workspace of the machine, so that the developer
# agents' Docker work (the API test runs and the local image builds) runs one at a time while
# their sessions plan and code in parallel (issue #442).
#
#   scripts/ci/docker-lock.sh <command> [<args>...]
#
# The lock is an exclusive flock(1) on SAAS_BTP_DOCKER_LOCK (/tmp/saas-btp-docker.lock by
# default), waited for up to SAAS_BTP_DOCKER_LOCK_WAIT seconds (3600 by default). The kernel
# releases it when this script exits, killed or not. The command runs without the lock's file
# descriptor, so that a process it leaves in the background does not keep the lock.
#
# A workload is of class full (by default: a whole test suite, an image build) or targeted
# (SAAS_BTP_DOCKER_LOCK_CLASS=targeted, which scripts/ci/test-api.sh sets for a run limited to
# one project; issue #495). A targeted workload passes the full ones waiting for the lock: a
# full workload takes the lock only when no targeted one is waiting. It never interrupts the
# workload holding the lock, and one workload still runs at a time. A waiting targeted
# workload is marked by a file named after its process in <lock>.targeted.d/.
#
# Each workload run leaves one line in docker-lock.jsonl, in RUN_LOG_DIR or else in the
# .claude/logs/runs/ directory of the git work tree it runs in (issue #494): its start, the
# seconds it waited for the lock and held it, its exit code and the command's name, which the
# run records collect (hooks/run-record.sh of the agent-delivery plugin, in atseandco/agent-delivery).
# Outside a work tree nothing is recorded, and a line that cannot be written never changes the
# exit code.
#
# Exit: the command's code; 75 when the wait bound is reached, the command not run; 2 on usage,
# or when flock is missing.

set -euo pipefail

[ $# -ge 1 ] || { echo "usage: docker-lock.sh <command> [<args>...]" >&2; exit 2; }
command -v flock > /dev/null || { echo "docker-lock: flock (util-linux) is required" >&2; exit 2; }

lock="${SAAS_BTP_DOCKER_LOCK:-/tmp/saas-btp-docker.lock}"
wait_s="${SAAS_BTP_DOCKER_LOCK_WAIT:-3600}"
case "$wait_s" in ''|*[!0-9]*) echo "docker-lock: SAAS_BTP_DOCKER_LOCK_WAIT must be a number of seconds: $wait_s" >&2; exit 2 ;; esac
class="${SAAS_BTP_DOCKER_LOCK_CLASS:-full}"
case "$class" in full|targeted) ;; *) echo "docker-lock: SAAS_BTP_DOCKER_LOCK_CLASS must be full or targeted: $class" >&2; exit 2 ;; esac
holder() { cat "$lock.holder" 2> /dev/null || echo "holder not recorded"; }
marks="$lock.targeted.d"
# True when a targeted workload is waiting; drops the marks of processes that are gone.
targeted_waiting() {
  local m found=1
  for m in "$marks"/*; do
    [ -e "$m" ] || continue
    if kill -0 "$(basename -- "$m")" 2> /dev/null; then found=0; else rm -f -- "$m"; fi
  done
  return "$found"
}

# Appends the workload's line; never fails the script.
record() { # waited held exit
  local dir root
  if [ -n "${RUN_LOG_DIR:-}" ]; then dir="$RUN_LOG_DIR"
  elif root="$(git rev-parse --show-toplevel 2> /dev/null)"; then dir="$root/.claude/logs/runs"
  else return 0; fi
  { mkdir -p "$dir" &&
    printf '{"at_epoch":%s,"waited_s":%s,"held_s":%s,"exit":%s,"command":"%s","class":"%s"}\n' \
      "$started" "$1" "$2" "$3" "$(basename -- "$cmd_name" | tr -dc 'A-Za-z0-9._-')" "$class" >> "$dir/docker-lock.jsonl"
  } 2> /dev/null || true
}
cmd_name="$1"
started=$(date +%s)

exec 9>> "$lock"
if ! flock -n 9; then
  echo "docker-lock: waiting for the Docker lock ($lock, $class workload), held by: $(holder)" >&2
  taken_ok=1
  if [ "$class" = targeted ]; then
    mkdir -p "$marks" 2> /dev/null && : > "$marks/$$" 2> /dev/null
    trap 'rm -f -- "$marks/$$"' EXIT
    flock -w "$wait_s" 9 && taken_ok=0
    rm -f -- "$marks/$$"
  else
    deadline=$(( started + wait_s ))
    while [ "$(date +%s)" -lt "$deadline" ]; do
      if ! targeted_waiting && flock -n 9; then taken_ok=0; break; fi
      sleep 0.5
    done
  fi
  if [ "$taken_ok" -ne 0 ]; then
    echo "docker-lock: the Docker lock is still held after ${wait_s} s, by: $(holder); the command was not run" >&2
    exit 75
  fi
  echo "docker-lock: lock taken after $(( $(date +%s) - started )) s" >&2
fi
taken=$(date +%s)
printf 'pid %s, %s, since %s\n' "$$" "$PWD" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$lock.holder"

rc=0
"$@" 9>&- || rc=$?
record "$(( taken - started ))" "$(( $(date +%s) - taken ))" "$rc"
exit "$rc"
