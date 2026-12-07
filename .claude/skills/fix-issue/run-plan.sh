#!/usr/bin/env bash
# The plan of an attempt, carried to the next attempt through the issue (issue #398).
# Plans live in issues, never in a repository file (issues-convention.md section 12).
#
#   run-plan.sh latest <issue>
#       prints the latest comment on the issue whose first line is exactly
#       "Run plan: continue" or "Run plan: stop", posted by the repository's owner
#       (author_association OWNER) or by the account the run authenticates as (gh api user).
#       The repository is public: a plan posted by anyone else is ignored, and counted.
#       First line printed: "run-plan: latest of #<issue>: comment <id> by <login>
#       (<association>) at <time>, <url>; ignored: <n>", then the comment's body.
#       0 found, 1 none (said on one line), 2 usage or a failed read.
#   run-plan.sh latest --from <comments.json> <login> <issue>
#       the same from saved JSON, <login> standing for the run's account (tests).
#
#   run-plan.sh post <issue> <continue|stop> <file>
#       posts on the issue a comment whose first line is "Run plan: <decision>", then a
#       blank line, then the file, which holds the sections "## Plan", "## Obligations"
#       and "## Ledger". The file goes through `review.sh scan` first; nothing is posted
#       unless it is clean. 0 posted, 2 usage, a missing section or a failed post,
#       3 a secret-shaped value, 9 a path of the repository (review.sh scan).
#   run-plan.sh post --to <body-file> <issue> <continue|stop> <file>
#       writes the body to <body-file> in place of posting it (tests).

set -euo pipefail

die() { echo "run-plan: $1" >&2; exit 2; }

HERE="$(dirname "$(realpath "$0")")"
command -v jq >/dev/null 2>&1 || die "jq is required"

number() { case "$1" in ''|*[!0-9]*) die "issue must be a number: $1" ;; esac; }

cmd_latest() {
  local comments login issue
  if [ "${1:-}" = "--from" ]; then
    [ $# -eq 4 ] || die "usage: run-plan.sh latest --from <comments.json> <login> <issue>"
    comments="$(cat "$2")" || die "cannot read $2"
    login="$3"; issue="$4"; number "$issue"
  else
    [ $# -eq 1 ] || die "usage: run-plan.sh latest <issue>"
    issue="$1"; number "$issue"
    login="$(gh api user --jq '.login')" || die "cannot read the account the run authenticates as"
    comments="$(gh api --paginate --slurp "repos/{owner}/{repo}/issues/$issue/comments?per_page=100" | jq 'add // []')" \
      || die "cannot read the comments of #$issue"
  fi
  [ -n "$login" ] || die "no account to accept plans from"

  local result
  result="$(jq -c --arg login "$login" '
    [ .[] | . + { line: ((.body // "") | split("\n")[0] | sub("\r$"; "")) }
          | select(.line | startswith("Run plan:")) ] as $all
    | [ $all[] | select(.line | test("^Run plan: (continue|stop)$"))
               | select(.author_association == "OWNER" or .user.login == $login) ] as $valid
    | { ignored: (($all | length) - ($valid | length)),
        plan: ($valid | sort_by(.created_at) | last) }' <<<"$comments")" || die "unreadable comments"

  local ignored; ignored="$(jq -r '.ignored' <<<"$result")"
  if [ "$(jq -r '.plan == null' <<<"$result")" = true ]; then
    echo "run-plan: no Run plan comment on #$issue by the repository's owner or $login; ignored: $ignored"
    return 1
  fi
  jq -r --arg n "$issue" --arg ignored "$ignored" '.plan
    | "run-plan: latest of #\($n): comment \(.id) by \(.user.login) (\(.author_association)) at \(.created_at), \(.html_url // "-"); ignored: \($ignored)",
      (.body | gsub("\r"; ""))' <<<"$result"
}

cmd_post() {
  local to=""
  if [ "${1:-}" = "--to" ]; then
    [ $# -eq 5 ] || die "usage: run-plan.sh post --to <body-file> <issue> <continue|stop> <file>"
    to="$2"; shift 2
  fi
  [ $# -eq 3 ] || die "usage: run-plan.sh post <issue> <continue|stop> <file>"
  local issue="$1" decision="$2" file="$3"
  number "$issue"
  case "$decision" in continue|stop) ;; *) die "decision must be continue or stop: $decision" ;; esac
  [ -f "$file" ] || die "no such file: $file"

  local section missing=""
  for section in "## Plan" "## Obligations" "## Ledger"; do
    grep -qxF -- "$section" "$file" || missing="$missing${missing:+, }$section"
  done
  [ -z "$missing" ] || die "$file lacks the section(s): $missing"

  local rc=0
  bash "$HERE/review.sh" scan "$file" || rc=$?
  [ "$rc" -eq 0 ] || { echo "run-plan: not posted (review.sh scan exit $rc)" >&2; exit "$rc"; }

  BODY="$(mktemp)"; trap 'rm -f "$BODY"' EXIT
  local body="$BODY"
  { printf 'Run plan: %s\n\n' "$decision"; cat "$file"; } > "$body"
  if [ -n "$to" ]; then
    cp "$body" "$to" || die "cannot write $to"
    echo "run-plan: written to $to"
  else
    local url
    url="$(gh api "repos/{owner}/{repo}/issues/$issue/comments" -F body=@"$body" --jq '.html_url')" \
      || die "the comment could not be posted on #$issue"
    echo "run-plan: posted $url"
  fi
}

case "${1:-}" in
  latest) shift; cmd_latest "$@" ;;
  post)   shift; cmd_post "$@" ;;
  *)      die "usage: run-plan.sh latest <issue> | post <issue> <continue|stop> <file>" ;;
esac
