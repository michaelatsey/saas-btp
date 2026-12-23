#!/usr/bin/env bash
#
# Whether a commit between two commits of main touched anything that makes the identity host image
# (ADR-ARCH-085 decision 5). Run by deploy-identity-staging.yml, in a clone that holds both commits
# (fetch-depth 0), so that a commit that leaves the image as it is does not restart the host:
#
#   scripts/ci/identity-image-changed.sh <deployed commit> <requested commit>
#
# Prints one line, `changed: <reason>` or `unchanged: <reason>`, and exits 0. Any other exit means that
# the answer is not known: the caller deploys.
#
# What makes the image: the context paths its Dockerfile copies, the Dockerfile, .dockerignore and the
# workflow that builds and publishes it. The paths are read from the Dockerfile at the requested commit:
# a commit in between that changed that list changed the Dockerfile, which counts by itself.
#
# Every commit after the deployed one is looked at, not the two ends compared: a change and its revert
# leave the two ends equal, and skipping the revert would let the change, deployed later, stay
# (ADR-ARCH-030 point 15).
#
# Tested by scripts/ci/deploy-identity-staging.test.sh.

set -euo pipefail

DOCKERFILE=apps/api/src/hosts/SaasBtp.Identity/Dockerfile

if [ "$#" -ne 2 ] || [ -z "$1" ] || [ -z "$2" ]; then
  echo "usage: identity-image-changed.sh <deployed commit> <requested commit>" >&2
  exit 2
fi
deployed=$1
requested=$2
for commit in "$deployed" "$requested"; do
  git rev-parse --verify --quiet "$commit^{commit}" >/dev/null || { echo "not a commit of this clone: $commit" >&2; exit 2; }
done
git merge-base --is-ancestor "$deployed" "$requested" || { echo "$deployed is not an ancestor of $requested" >&2; exit 2; }

# The sources of every COPY from the build context. A form this does not read, whose paths would be
# missed, is refused: ADD, the JSON form, a line continuation, a wildcard, a variable, any flag but
# --from, a stage's files being no path of the context.
dockerfile=$(git show "$requested:$DOCKERFILE")
sources=$(awk '
  toupper($1) == "ADD" { print "unreadable instruction: " $0 > "/dev/stderr"; exit 3 }
  toupper($1) == "COPY" {
    if ($2 ~ /^--from=/) next
    if (NF < 3 || $0 ~ /[][*?$"\\]/ || $2 ~ /^--/) { print "unreadable instruction: " $0 > "/dev/stderr"; exit 3 }
    for (i = 2; i < NF; i++) print $i
  }' <<<"$dockerfile")
if [ -z "$sources" ]; then
  echo "no path read from $DOCKERFILE at $requested" >&2
  exit 3
fi
mapfile -t paths <<<"$sources"
paths+=("$DOCKERFILE" .dockerignore .github/workflows/publish-api-images.yml)

# Literal pathspecs, from the root of the work tree. --full-history: no commit is left out because a
# merge's result equals one of its parents.
touching=$(git --literal-pathspecs -C "$(git rev-parse --show-toplevel)" \
  rev-list --full-history "$deployed..$requested" -- "${paths[@]}")
if [ -n "$touching" ]; then
  echo "changed: $(wc -l <<<"$touching" | tr -d ' ') commit(s) of $deployed..$requested touch what makes the image, the latest ${touching%%$'\n'*}"
else
  echo "unchanged: no commit of $deployed..$requested touches the ${#paths[@]} paths that make the image"
fi
