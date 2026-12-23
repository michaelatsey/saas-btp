#!/usr/bin/env bash
#
# Replaces the container of a Coolify Docker Image application by another digest with one instance,
# never two (ADR-ARCH-085 decisions 6 and 7), and reads what that needs. Coolify's own rolling update
# starts the new container before it stops the old one: here the application is stopped first, and
# deployed only once nothing of it runs and no deployment of it is under way. Run by
# deploy-identity-staging.yml.
#
#   scripts/ci/coolify-single-instance.sh check-version
#       exits 0 when Coolify is at least v4.5.1, the first version in which a failed stop is an error
#       and does not leave the application's status at "exited"
#   scripts/ci/coolify-single-instance.sh wait-settled
#       waits until every deployment of the application has ended
#   scripts/ci/coolify-single-instance.sh read
#       prints the application's image name, tag and status, one per line
#   scripts/ci/coolify-single-instance.sh replace <image name> <sha256:digest>
#
# Environment: COOLIFY_URL (https://<host>), APP_UUID, COOLIFY_API_TOKEN (read, write and deploy
# abilities). The token goes to curl through a config read from a pipe, never through its arguments.
# Everything but `read`'s answer goes to the log; every failure exits non-zero after an ::error:: line,
# having changed nothing more.
#
# Tested by scripts/ci/deploy-identity-staging.test.sh.

set -euo pipefail

# The limits, in seconds, on the clock: a slow answer counts. Their sum, three settled readings and two
# holds included, is under the timeout of deploy-identity-staging.yml's job (its test checks it), so that
# these errors are reached first.
SETTLED_LIMIT=600
STOP_LIMIT=300
DEPLOYMENT_LIMIT=900
HEALTHY_LIMIT=180
INTERVAL=10

# How long the application must read as stopped (is_stopped, below) before it is taken for stopped: longer
# than two of Coolify's refreshes, which run every minute.
STOPPED_FOR=150

# How long after its last update a deployment counts as ended. "failed" is written before Coolify
# removes the container that failed, and the application's status follows within a minute or so.
ENDED_AFTER=300
# "cancelled-by-user" is written when the cancellation is asked, whatever the job is doing: only the
# longest a deployment job may last, 3600 s in Coolify's source, says that it is over.
CANCELLED_AFTER=3600

PAGE=100

log() { echo "$*" >&2; }
clock() { date -u +%s; }
fail() { echo "::error::$*" >&2; exit 1; }

coolify() {
  printf 'header = "Authorization: Bearer %s"\n' "$COOLIFY_API_TOKEN" \
    | curl --silent --show-error --fail-with-body --max-time 30 --config - "$@"
}

# reading <limit> <what> <function>: calls the function every INTERVAL seconds until it returns 0.
# 1 means "not yet", 2 "the answer could not be read", which fails after three in a row, 3 "never".
# Returns 0, or 1 once it has said why it gave up. The caller calls it in a condition, where bash
# ignores set -e: each function tests its own commands.
reading() {
  local limit=$1 what=$2 check=$3 unread=0 result until
  until=$(($(clock) + limit))
  while true; do
    result=0
    "$check" || result=$?
    case "$result" in
      0) return 0 ;;
      1) unread=0 ;;
      2)
        unread=$((unread + 1))
        if ((unread >= 3)); then
          log "::error::$what: Coolify's answer could not be read three times in a row."
          return 1
        fi
        ;;
      *) return 1 ;;
    esac
    if (($(clock) >= until)); then
      log "::error::$what: not within $((limit / 60)) minutes."
      return 1
    fi
    sleep "$INTERVAL"
  done
}

# Every deployment of the application, all pages: one {uuid, status, updated_at} object per line, in
# $deployments. Fails unless as many distinct deployments as the listing's count are read.
list_deployments() {
  local page rows skip=0 count held
  deployments=
  while true; do
    page=$(coolify "$COOLIFY_URL/api/v1/deployments/applications/$APP_UUID?skip=$skip&take=$PAGE") || return 1
    jq -e '(.count | type == "number") and (.deployments | type == "array")
           and all(.deployments[]; (.deployment_uuid | type == "string") and (.status | type == "string"))' \
      <<<"$page" >/dev/null 2>&1 || return 1
    count=$(jq -r '.count' <<<"$page") || return 1
    rows=$(jq -c '.deployments[] | {uuid: .deployment_uuid, status, updated_at}' <<<"$page") || return 1
    deployments+=$rows$'\n'
    held=$(jq -s 'unique_by(.uuid) | length' <<<"$deployments") || return 1
    if ((held >= count)); then return 0; fi
    # An empty page before the count is reached: the listing is not complete.
    if [[ -z "$rows" ]]; then return 1; fi
    skip=$((skip + PAGE))
  done
}

settled() {
  local now verdict
  if ! list_deployments; then
    log "The application's deployments could not be read."
    return 2
  fi
  now=$(clock) || return 2
  # The first deployment that has not ended, as "wait <why>", or that cannot be read, as "unread <why>";
  # nothing when every one has ended. A date that does not match gives no value: "// null" keeps it from
  # being passed over as if it had ended. The date is a full timestamp in UTC, as Coolify writes it: anything
  # else would be read as another time.
  verdict=$(jq -rs --argjson now "$now" --argjson ended "$ENDED_AFTER" --argjson cancelled "$CANCELLED_AFTER" '
    first(.[]
      | {finished: $ended, failed: $ended, skipped: $ended, "cancelled-by-user": $cancelled}[.status] as $needed
      | if $needed == null then "wait Deployment \(.uuid) is \u0027\(.status)\u0027."
        else
          ((try (.updated_at | capture("^(?<t>[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2})([.][0-9]+)?(Z|[+]00:00)$").t + "Z" | fromdateiso8601) catch null) // null) as $at
          | if $at == null then "unread Deployment \(.uuid) has no readable date of update."
            elif $now - $at < $needed then "wait Deployment \(.uuid) is \u0027\(.status)\u0027 since \($now - $at) s only; it counts as ended after \($needed) s."
            else empty end
        end) // empty' <<<"$deployments") || return 2
  if [[ -n "$verdict" ]]; then
    log "${verdict#* }"
    if [[ "$verdict" == unread* ]]; then return 2; else return 1; fi
  fi
  log "No deployment of the application is under way."
}

wait_settled() { reading "$SETTLED_LIMIT" "Waiting for the application's deployments to end" settled; }

# The application's image name, tag and status in $name, $tag and $state; whether Coolify holds that a
# container of it exists in $present, and whether it reaches the server in $reached: "true", "false", or
# "null" when the answer does not say.
read_application() {
  local application
  application=$(coolify "$COOLIFY_URL/api/v1/applications/$APP_UUID") || return 1
  jq -e '.status | type == "string" and length > 0' <<<"$application" >/dev/null 2>&1 || return 1
  name=$(jq -r '.docker_registry_image_name // empty' <<<"$application" | tr -d '\r\n') || return 1
  tag=$(jq -r '.docker_registry_image_tag // empty' <<<"$application" | tr -d '\r\n') || return 1
  state=$(jq -r '.status' <<<"$application" | tr -d '\r\n') || return 1
  present=$(jq -r '.container_present | tostring' <<<"$application" | tr -d '\r\n') || return 1
  reached=$(jq -r '.server_status | tostring' <<<"$application" | tr -d '\r\n') || return 1
}

log_application() { log "Application status: $state; container present: $present; server reached: $reached"; }

# "exited" and "exited:<health>" are stopped, nothing else is, and only with the proof that the container is
# gone: Coolify also writes "exited" on every application of a server it cannot reach, for as long as it
# cannot, while their containers run. It writes container_present false in two cases only: a stop that
# removed the containers without an error, or a refresh that listed the server's containers without this
# application's. An answer without the field, or from a server not reached, proves nothing.
is_stopped() {
  [[ "$state" == exited || "$state" == exited:* ]] && [[ "$present" == false && "$reached" == true ]]
}

stopped() {
  read_application || return 2
  log_application
  is_stopped
}

# The last word before the digest changes: read again when it could not be, final when it is not stopped.
still_stopped() {
  read_application || return 2
  is_stopped || { log_application; return 3; }
}

# Returns 0 once the application has read as stopped for STOPPED_FOR seconds, 1 as soon as it reads as
# anything else, 2 when it cannot be read three times in a row.
stays_stopped() {
  local until unread=0
  until=$(($(clock) + STOPPED_FOR))
  while true; do
    if read_application; then
      unread=0
      if ! is_stopped; then
        log_application
        return 1
      fi
      if (($(clock) >= until)); then return 0; fi
    else
      unread=$((unread + 1))
      if ((unread >= 3)); then return 2; fi
    fi
    sleep "$INTERVAL"
  done
}

healthy() {
  read_application || return 2
  log_application
  [[ "$state" == running:healthy ]]
}

followed() {
  local status
  status=$(coolify "$COOLIFY_URL/api/v1/deployments/$deployment" | jq -er '.status | strings') || return 2
  log "Deployment $deployment: $status"
  case "$status" in
    finished) return 0 ;;
    queued | in_progress) return 1 ;;
    *)
      log "::error::Coolify deployment $deployment ended as '$status'."
      ended=true
      return 3
      ;;
  esac
}

check_version() {
  local version major minor patch
  version=$(coolify "$COOLIFY_URL/api/v1/version") || fail "Coolify's version could not be read."
  # A pre-release of 4.5.1 may not hold the change: only a plain version is accepted.
  if ! [[ "$version" =~ ^\"?v?([0-9]{1,5})\.([0-9]{1,5})\.([0-9]{1,5})\"?$ ]]; then
    fail "Coolify's version could not be read."
  fi
  major=$((10#${BASH_REMATCH[1]}))
  minor=$((10#${BASH_REMATCH[2]}))
  patch=$((10#${BASH_REMATCH[3]}))
  log "Coolify $major.$minor.$patch"
  if ((major < 4 || (major == 4 && (minor < 5 || (minor == 5 && patch < 1))))); then
    fail "Coolify $major.$minor.$patch does not report a failed stop, so one instance cannot be guaranteed. Update it to v4.5.1 or later (ADR-ARCH-085 decision 7)."
  fi
}

# Points the application at $payload's image.
pointed() {
  coolify --request PATCH --header 'Content-Type: application/json' --data "$payload" \
    "$COOLIFY_URL/api/v1/applications/$APP_UUID" >&2 || return 2
  log ""
}

replace() {
  local image=$1 digest=$2 new_tag response message held
  [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]] || fail "Not a digest: $digest"
  new_tag="sha256-${digest#sha256:}"

  check_version
  wait_settled || fail "The application is left as it is."
  read_application || fail "The application could not be read; it is left as it is."
  if is_stopped; then
    log "The application reads as already stopped ($state)."
    held=0
    stays_stopped || held=$?
    if ((held == 2)); then fail "The application could not be read; it is left as it is."; fi
  else
    held=1
  fi
  # No stop is asked of an application proved stopped: its end could not be told from the status
  # already read, and Coolify runs it when its queue allows, possibly once the new container has started.
  if ((held != 0)); then
    log "Stopping the application ($state)."
    coolify --request POST "$COOLIFY_URL/api/v1/applications/$APP_UUID/stop?docker_cleanup=false" >&2 \
      || fail "Coolify did not take the stop request; the image is left as it is."
    log ""
    reading "$STOP_LIMIT" "Waiting for the application to stop" stopped \
      || fail "The application is not proved stopped; its image is left as it is. Coolify may still run the stop later, and take down the container that runs then."
    stays_stopped || fail "The application is not read as stopped any more; its image is left as it is, and nothing is deployed."
  fi

  # Again: a deployment may have started since the first reading, and left a container.
  wait_settled || fail "The application's image is left as it is, and nothing is deployed."
  reading 60 "Reading the application before its image changes" still_stopped \
    || fail "The application is not read as stopped any more; its image is left as it is, and nothing is deployed."

  # Coolify refuses "sha256:" in a tag; it deploys the tag "sha256-<hex>" as <image>@sha256:<hex>
  # (ADR-ARCH-024). Asked again when it fails, being the same whatever the number of times: the
  # application is down meanwhile.
  payload=$(jq -n --arg name "$image" --arg tag "$new_tag" \
    '{docker_registry_image_name: $name, docker_registry_image_tag: $tag}')
  reading 60 "Setting the application's image" pointed || fail "Coolify refused the new image; nothing is deployed."
  log "Application set to $image, tag $new_tag"

  response=$(coolify --request POST "$COOLIFY_URL/api/v1/deploy?uuid=$APP_UUID") \
    || fail "Coolify did not take the deployment request."
  log "$response"
  message=$(jq -r '.deployments[0].message // empty' <<<"$response" 2>/dev/null) || message=
  deployment=$(jq -r '.deployments[0].deployment_uuid // empty' <<<"$response" 2>/dev/null) || deployment=
  # A deployment already queued is answered with a uuid that is not this request's.
  if [[ "$message" == *"already queued"* || ! "$deployment" =~ ^[A-Za-z0-9_-]+$ ]]; then
    fail "Coolify did not queue a new deployment (${message:-no deployment in the response})."
  fi

  ended=false
  if ! reading "$DEPLOYMENT_LIMIT" "Following Coolify deployment $deployment" followed; then
    if [[ "$ended" == false ]]; then
      # Best effort: whatever Coolify answers, the deployment may still go on. The next run waits
      # until it has read that it ended.
      log "Deployment $deployment is no longer followed: asking Coolify to cancel it."
      coolify --request POST "$COOLIFY_URL/api/v1/deployments/$deployment/cancel" >&2 \
        || log "The cancellation was not accepted."
    fi
    fail "The deployment of $image@$digest did not succeed."
  fi

  reading "$HEALTHY_LIMIT" "Waiting for the application to be running:healthy" healthy \
    || fail "Coolify deployment $deployment finished, but the application is not reported running:healthy."
  if [[ "$name" != "$image" || "$tag" != "$new_tag" ]]; then
    fail "The application points at '$name', tag '$tag', not at $image@$digest."
  fi
  log "$image@$digest deployed by Coolify deployment $deployment; status $state"
}

if ! [[ "${COOLIFY_URL:-}" =~ ^https://[^/]+$ ]] || ! [[ "${APP_UUID:-}" =~ ^[A-Za-z0-9_-]+$ ]] \
    || [[ -z "${COOLIFY_API_TOKEN:-}" ]]; then
  fail "Set COOLIFY_URL (https://<host>, no trailing slash), the application's uuid and COOLIFY_API_TOKEN in the staging Environment."
fi

case "${1:-} $#" in
  "check-version 1") check_version ;;
  "wait-settled 1") wait_settled ;;
  "read 1")
    read_application || fail "The application could not be read."
    printf '%s\n%s\n%s\n' "$name" "$tag" "$state"
    ;;
  "replace 3") replace "$2" "$3" ;;
  *)
    echo "usage: coolify-single-instance.sh check-version | wait-settled | read | replace <image name> <sha256:digest>" >&2
    exit 2
    ;;
esac
