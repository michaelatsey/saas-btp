# shellcheck shell=bash
#
# The calls to the Coolify API, through Cloudflare Access (issue #524). Sourced, not run, by
# the steps of deploy-api-staging.yml and deploy-web-staging.yml and by coolify-single-instance.sh, whose
# shell has pipefail set:
#
#   coolify_settings
#       fails, naming every setting that is missing or malformed, never its value
#   coolify <kind of answer> <curl arguments>
#       prints the answer. Returns $COOLIFY_REFUSED, after an ::error:: line, when Access or Coolify
#       refuses the request, or when the answer is a redirection or not the one Coolify gives to such a
#       request (coolify_expected, below); 1, after a plain line, on any other failure, which asking again
#       may pass
#
# Environment: COOLIFY_URL (https://<host>), APP_UUID, COOLIFY_API_TOKEN, and the service token of
# Cloudflare Access, COOLIFY_ACCESS_CLIENT_ID and COOLIFY_ACCESS_CLIENT_SECRET. The three credentials go
# to curl through a config read from a pipe, never through its arguments, and are taken out of whatever
# an answer holds.
#
# Tested by scripts/ci/deploy-api-staging.test.sh, scripts/ci/deploy-identity-staging.test.sh and
# scripts/ci/deploy-web-staging.test.sh.

COOLIFY_REFUSED=4
COOLIFY_CREDENTIALS=(COOLIFY_API_TOKEN COOLIFY_ACCESS_CLIENT_ID COOLIFY_ACCESS_CLIENT_SECRET)

coolify_settings() {
  local LC_ALL=C wrong=() name
  [[ "${COOLIFY_URL:-}" =~ ^https://[^/]+$ ]] || wrong+=("COOLIFY_URL (https://<host>, no trailing slash)")
  [[ "${APP_UUID:-}" =~ ^[A-Za-z0-9_-]+$ ]] \
    || wrong+=("the application's uuid (COOLIFY_API_APPLICATION_UUID, COOLIFY_IDENTITY_APPLICATION_UUID or COOLIFY_WEB_APPLICATION_UUID)")
  # Each goes between quotes on a line of curl's config: no space, line break, quote or backslash.
  for name in "${COOLIFY_CREDENTIALS[@]}"; do
    if [[ -z "${!name:-}" || "${!name}" == *[![:graph:]]* || "${!name}" == *[\"\\]* ]]; then wrong+=("$name"); fi
  done
  if ((${#wrong[@]})); then
    printf -v name ', %s' "${wrong[@]}"
    echo "::error::Missing or malformed in the staging Environment: ${name#, }." >&2
    return 1
  fi
}

# coolify_redacted <text>: the text without the credentials.
coolify_redacted() {
  local text=$1 name
  for name in "${COOLIFY_CREDENTIALS[@]}"; do text=${text//"${!name}"/***}; done
  printf '%s' "$text"
}

# coolify_expected <kind> <body>: whether the body is what Coolify answers to such a request, from its
# source (app/Http/Controllers/Api). The content type does not say it: the version is plain text sent as
# HTML. Slurped, so that an empty body is no answer.
coolify_expected() {
  local test
  case "$1" in
    version)
      [[ "$2" =~ ^[[:space:]]*\"?v?[0-9]+(\.[0-9]+)+([-+][A-Za-z0-9.+-]+)?\"?[[:space:]]*$ ]]
      return
      ;;
    application) test='.uuid == $uuid and (.status | type == "string")' ;;
    updated) test='.uuid == $uuid' ;;
    deployments) test='(.count | type == "number") and (.deployments | type == "array")' ;;
    queued) test='.deployments | type == "array"' ;;
    deployment) test='all(.deployment_uuid, .status; type == "string")' ;;
    message) test='.message | type == "string"' ;;
    *)
      echo "coolify: unknown kind of answer '$1'" >&2
      return 2
      ;;
  esac
  jq -es --arg uuid "$APP_UUID" "length == 1 and (.[0] | type == \"object\" and ($test))" <<<"$2" >/dev/null 2>&1
}

coolify() {
  local kind=$1 answer code=0 status redirect body said
  shift
  # A redirection is not followed: it would take the credentials elsewhere, and the API gives none.
  answer=$(printf 'header = "Authorization: Bearer %s"\nheader = "CF-Access-Client-Id: %s"\nheader = "CF-Access-Client-Secret: %s"\n' \
      "$COOLIFY_API_TOKEN" "$COOLIFY_ACCESS_CLIENT_ID" "$COOLIFY_ACCESS_CLIENT_SECRET" \
    | curl --silent --show-error --max-time 30 --config - --write-out '\n%{http_code} %{redirect_url}' "$@") || code=$?
  if ((code != 0)); then
    echo "The Coolify API did not answer (curl exit code $code)." >&2
    return 1
  fi
  read -r status redirect <<<"${answer##*$'\n'}"
  body=$(coolify_redacted "${answer%$'\n'*}")

  if [[ "$status" == 2?? ]] && coolify_expected "$kind" "$body"; then
    printf '%s\n' "$body"
    return 0
  fi

  # What Coolify says of an error; empty when the body is not a JSON object, which it always answers then.
  said=$(jq -ces 'if length == 1 and (.[0] | type == "object")
                  then .[0] | {message, errors} | with_entries(select(.value != null)) else empty end' <<<"$body" 2>/dev/null) || said=
  said=$(coolify_redacted "$said")
  said=${said:0:500}

  local token="Check COOLIFY_ACCESS_CLIENT_ID and COOLIFY_ACCESS_CLIENT_SECRET in the staging Environment, the service token's expiry, and the application's Service Auth policy."
  # The address of a redirection is not shown: Access signs its own.
  case "$status" in
    2??) echo "::error::The answer (HTTP $status) is not Coolify's: check COOLIFY_URL in the staging Environment." >&2 ;;
    3??)
      if [[ "$redirect" =~ ^https://([A-Za-z0-9-]+\.)+cloudflareaccess\.com([/?:#]|$) ]]; then
        echo "::error::Cloudflare Access refused the request (HTTP $status to its sign-in page): it received no service token it knows. $token" >&2
      else
        echo "::error::The answer is a redirection (HTTP $status), which Coolify's API never gives: check COOLIFY_URL in the staging Environment." >&2
      fi
      ;;
    401 | 403)
      if [[ -n "$said" ]]; then
        echo "::error::Coolify refused the request (HTTP $status): check COOLIFY_API_TOKEN in the staging Environment, and its read, write and deploy abilities. Coolify's answer: $said" >&2
      else
        echo "::error::Cloudflare Access refused the request (HTTP $status, a page that is not Coolify's). $token" >&2
      fi
      ;;
    *)
      [[ -n "$said" ]] || said="the answer is not Coolify's, check COOLIFY_URL in the staging Environment."
      echo "The Coolify API failed (HTTP $status): $said" >&2
      return 1
      ;;
  esac
  return "$COOLIFY_REFUSED"
}
