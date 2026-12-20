#!/usr/bin/env bash
#
# The agents' GitHub identity in ATSE & Co's repositories (issue #459, ADR-ORG-015): installation
# tokens of the GitHub App atseandco-dev-agents, minted on the workstation for the repository of
# the work tree it runs in, and served to git and gh for the whole session.
#
#   github-app-token.sh token                 prints a token valid for 10 minutes at least
#   github-app-token.sh git-credential <op>   git credential helper: answers "get" for
#                                             https://github.com, ignores "store" and "erase"
#   github-app-token.sh setup                 sets, in the work tree's local git config, this
#                                             helper for https://github.com and the App's bot
#                                             account as commit author
#
# The App's client ID, installation ID and private key are read from Doppler (GITHUB_APP_CLIENT_ID,
# GITHUB_APP_INSTALLATION_ID, GITHUB_APP_PRIVATE_KEY) through the service token stored for the
# agent workspace (ADR-ORG-008 §2): `doppler secrets get <name> --plain`, run from the work tree.
# The key stays in this process's memory: it is never printed, written to a file or passed on a
# command line; openssl reads it through a pipe.
#
# A token is requested for the work tree's repository alone (its origin on github.com) and the
# five permissions the App holds, and refused if GitHub answers with anything wider. It lives one
# hour (GitHub's documentation); it is cached outside the work tree, in AGENT_APP_TOKEN_CACHE or
# else ${XDG_CACHE_HOME:-~/.cache}/agent-app-token, one file per repository, mode 0600 in a
# directory 0700, and replaced once less than 10 minutes remain. A failed request never falls
# back to the cached token.
#
# Exit: 0 done; 1 GitHub or Doppler refused or failed; 2 usage, no work tree, an origin that is
# not on github.com, a missing secret, or a cache inside the work tree.

set -uo pipefail

API="https://api.github.com"
API_VERSION="2026-03-10"
RENEW_BEFORE=600
PERMISSIONS='{"contents":"write","issues":"write","metadata":"read","pull_requests":"write","workflows":"write"}'
SELF="$(realpath "$0")"

die() { local code="$1"; shift; echo "github-app-token: $*" >&2; exit "$code"; }
for c in jq openssl curl doppler git flock; do
  command -v "$c" > /dev/null || die 2 "$c is required"
done

# The work tree, its repository on github.com (owner and name), and the cache file.
work_tree() {
  TOP="$(git rev-parse --show-toplevel 2> /dev/null)" || die 2 "not inside a git work tree"
  local url; url="$(git -C "$TOP" remote get-url origin 2> /dev/null)" || die 2 "the work tree has no origin"
  case "$url" in
    https://github.com/*) url="${url#https://github.com/}" ;;
    git@github.com:*) url="${url#git@github.com:}" ;;
    ssh://git@github.com/*) url="${url#ssh://git@github.com/}" ;;
    *) die 2 "origin is not a repository on github.com: $url" ;;
  esac
  url="${url%.git}"; OWNER="${url%%/*}"; REPO="${url#*/}"
  case "$OWNER/$REPO" in */*/*|/*|*/) die 2 "cannot read owner/repository from origin" ;; esac
  CACHE_DIR="${AGENT_APP_TOKEN_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/agent-app-token}"
  local abs; abs="$(realpath -m -- "$CACHE_DIR")"
  case "$abs/" in "$TOP"/*) die 2 "refused: the token cache would be inside the work tree ($abs)" ;; esac
  CACHE_DIR="$abs"; CACHE="$CACHE_DIR/${OWNER}__${REPO}.json"
}

secret() { # name -> value on stdout
  local v
  v="$(cd "$TOP" && doppler secrets get "$1" --plain 2> /dev/null)" && [ -n "$v" ] \
    || die 2 "cannot read $1 from Doppler (service token of this workspace, ADR-ORG-008 §2)"
  printf '%s' "$v"
}

b64url() { openssl base64 -A | tr '+/' '-_' | tr -d '='; }

# A JWT for the App: RS256, issued 60 s in the past, expiring 9 minutes ahead (10 at most),
# the client ID as issuer (GitHub's documentation recommends it).
jwt() {
  local key client now head body sig
  key="$(secret GITHUB_APP_PRIVATE_KEY)" || exit 2
  client="$(secret GITHUB_APP_CLIENT_ID)" || exit 2
  now=$(date +%s)
  head="$(printf '{"typ":"JWT","alg":"RS256"}' | b64url)"
  body="$(jq -cn --arg iss "$client" --argjson iat $((now - 60)) --argjson exp $((now + 540)) \
    '{iat: $iat, exp: $exp, iss: $iss}' | b64url)"
  sig="$(printf '%s' "$head.$body" | openssl dgst -sha256 -sign <(printf '%s\n' "$key") 2> /dev/null | b64url)"
  [ -n "$sig" ] || die 1 "could not sign the JWT with GITHUB_APP_PRIVATE_KEY"
  printf '%s.%s.%s' "$head" "$body" "$sig"
}

# api METHOD PATH BEARER [BODY] -> the response body on stdout; the status in STATUS. The
# bearer and the body reach curl through files under a private directory, never argv.
api() {
  local method="$1" path="$2" bearer="$3" data="${4:-}" tmp out
  tmp="$(mktemp -d)"; chmod 700 "$tmp"
  printf 'Authorization: Bearer %s' "$bearer" > "$tmp/auth"
  local args=(-sS -X "$method" -H "Accept: application/vnd.github+json"
              -H "X-GitHub-Api-Version: $API_VERSION" -H "@$tmp/auth" -w '\n%{http_code}')
  if [ -n "$data" ]; then printf '%s' "$data" > "$tmp/body"; args+=(--data "@$tmp/body"); fi
  out="$(curl "${args[@]}" "$API$path" 2> "$tmp/err")" || { rm -rf "$tmp"; die 1 "$method $path: curl failed"; }
  rm -rf "$tmp"
  STATUS="${out##*$'\n'}"; BODY="${out%$'\n'*}"
}

valid_cached() { # prints the cached token when it has RENEW_BEFORE seconds left at least
  [ -s "$CACHE" ] || return 1
  local tok exp
  tok="$(jq -r '.token // empty' "$CACHE" 2> /dev/null)" || return 1
  exp="$(jq -r '.expires_epoch // 0' "$CACHE" 2> /dev/null)" || return 1
  [ -n "$tok" ] && [ "$exp" -gt $(( $(date +%s) + RENEW_BEFORE )) ] || return 1
  printf '%s' "$tok"
}

mint() {
  local iid req exp_epoch
  iid="$(secret GITHUB_APP_INSTALLATION_ID)" || exit 2
  case "$iid" in ''|*[!0-9]*) die 2 "GITHUB_APP_INSTALLATION_ID is not a number" ;; esac
  req="$(jq -cn --arg r "$REPO" --argjson p "$PERMISSIONS" '{repositories: [$r], permissions: $p}')"
  local j; j="$(jwt)" || exit $?
  api POST "/app/installations/$iid/access_tokens" "$j" "$req"
  [ "$STATUS" = 201 ] || die 1 "GitHub refused the installation token: HTTP $STATUS $(jq -r '.message // empty' <<<"$BODY" 2> /dev/null)"
  # Never accept a token wider than requested.
  jq -e --arg r "$REPO" '[.repositories[]?.name] == [$r]' <<<"$BODY" > /dev/null \
    || die 1 "refused: the token covers other repositories than $OWNER/$REPO"
  jq -e --argjson p "$PERMISSIONS" '.permissions == $p' <<<"$BODY" > /dev/null \
    || die 1 "refused: the token's permissions differ from the five requested"
  exp_epoch="$(date -d "$(jq -r .expires_at <<<"$BODY")" +%s 2> /dev/null)" || die 1 "unreadable expires_at"
  ( umask 077
    jq -c --argjson e "$exp_epoch" --arg repo "$OWNER/$REPO" \
      '{token, expires_at, expires_epoch: $e, repository: $repo, permissions}' <<<"$BODY" > "$CACHE.tmp" \
      && mv -f "$CACHE.tmp" "$CACHE" ) || die 1 "cannot write the cache $CACHE"
  jq -r .token "$CACHE"
}

token() {
  work_tree
  ( umask 077; mkdir -p "$CACHE_DIR" ) && chmod 700 "$CACHE_DIR" || die 1 "cannot create $CACHE_DIR"
  exec 8> "$CACHE.lock"; flock -w 60 8 || die 1 "the cache is locked by another request"
  valid_cached && return 0
  mint
}

git_credential() { # git's credential helper protocol on stdin (gitcredentials(7))
  case "${1:-}" in
    get) ;;
    store|erase) cat > /dev/null; return 0 ;;
    *) die 2 "git-credential: get, store or erase" ;;
  esac
  local line protocol="" host=""
  while IFS= read -r line && [ -n "$line" ]; do
    case "$line" in protocol=*) protocol="${line#protocol=}" ;; host=*) host="${line#host=}" ;; esac
  done
  [ "$protocol" = https ] && [ "$host" = github.com ] || return 0
  local tok; tok="$(token)" || exit $?
  printf 'username=x-access-token\npassword=%s\n' "$tok"
}

setup() {
  work_tree
  local tok slug id
  tok="$(token)" || exit $?
  local j; j="$(jwt)" || exit $?
  api GET /app "$j"
  [ "$STATUS" = 200 ] || die 1 "GET /app: HTTP $STATUS"
  slug="$(jq -r '.slug // empty' <<<"$BODY")"; [ -n "$slug" ] || die 1 "GET /app: no slug"
  api GET "/users/${slug}%5Bbot%5D" "$tok"
  [ "$STATUS" = 200 ] || die 1 "GET /users/${slug}[bot]: HTTP $STATUS"
  id="$(jq -r '.id // empty' <<<"$BODY")"; [ -n "$id" ] || die 1 "no id for ${slug}[bot]"
  # An empty helper resets the list built from the system and global configuration
  # (gitcredentials(7)), so that no other helper, the maintainer's included, is asked.
  git -C "$TOP" config --local --replace-all credential.helper ""
  git -C "$TOP" config --local --replace-all credential.https://github.com.helper "!bash $SELF git-credential"
  git -C "$TOP" config --local user.name "${slug}[bot]"
  git -C "$TOP" config --local user.email "${id}+${slug}[bot]@users.noreply.github.com"
  echo "github-app-token: $TOP pushes to $OWNER/$REPO with the App's tokens and commits as ${slug}[bot]"
}

case "${1:-}" in
  token) token ;;
  git-credential) shift; git_credential "$@" ;;
  setup) setup ;;
  *) die 2 "usage: github-app-token.sh token | git-credential <get|store|erase> | setup" ;;
esac
