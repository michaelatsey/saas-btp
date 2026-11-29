#!/usr/bin/env bash
#
# The check of the generated client packages, locally and in CI (ADR-ARCH-018 decision 4,
# ADR-ARCH-059 decision 11):
#
#   scripts/ci/check-clients.sh
#
# Run from the repository root, after `pnpm install --frozen-lockfile`. It deletes the
# generated src/ of each client package, generates it again from the committed OpenAPI
# documents, and fails when:
#   - the result differs from the git index, or leaves a file git does not track, anywhere
#     under packages/: a document changed without regenerating its client (src/openapi.sha256
#     records each document's digest, so a change that leaves the code identical still shows),
#     a generated file edited by hand, or a file added to src/ by hand;
#   - a package's exports target does not exist after generation;
#   - a file of a package refers to apps/api anywhere but in the package's generate script,
#     which reads the document as an input file;
#   - a package does not type-check.
#
# The comparison is against the index: in CI, a fresh checkout, the index is the commit under
# test. Locally, stage the result before running the check. The script regenerates src/ in
# place, so it discards any change made there by hand.

set -euo pipefail

PACKAGES=(packages/api-client packages/identity-client)

fail() { echo "::error::$1" >&2; exit 1; }

[ -f pnpm-workspace.yaml ] || fail "Run this script from the repository root."

for package in "${PACKAGES[@]}"; do
  rm -rf -- "$package/src"
done

pnpm run generate:clients

# The entry point, and the generated client a consumer configures (Hey API's client.gen, the
# instance, and client, createClient): every exports target must be a generated file.
for package in "${PACKAGES[@]}"; do
  targets=$(node -e 'const p = require(process.argv[1]); const e = p.exports ?? {}; if (!e["."]) process.exit(1); process.stdout.write(Object.values(e).join("\n"))' "./$package/package.json") \
    || fail "$package/package.json has no exports entry for \".\"."
  while IFS= read -r target; do
    [ -f "$package/$target" ] || fail "$package: the exports target $target was not generated."
  done <<< "$targets"
done

if ! git diff --exit-code --stat -- packages; then
  fail "packages/ differs from what the generator writes from apps/api/openapi: run 'pnpm run generate:clients' and commit the result. Generated files are never edited by hand."
fi
untracked=$(git ls-files --others --exclude-standard -- packages)
if [ -n "$untracked" ]; then
  echo "$untracked" >&2
  fail "The generator wrote files that are not committed: run 'pnpm run generate:clients' and commit the result."
fi

# Every file of the packages that git sees (tracked, or untracked and not ignored), so that
# node_modules/ is left out. In package.json only the generate script may name apps/api.
references=()
while IFS= read -r -d '' file; do
  if [[ "$file" == */package.json ]]; then
    if node -e 'const p = require(process.argv[1]); delete p.scripts?.generate; process.exit(JSON.stringify(p).includes("apps/api") ? 0 : 1)' "./$file"; then
      references+=("$file")
    fi
  elif grep -q -F 'apps/api' -- "$file"; then
    references+=("$file")
  fi
done < <(git ls-files -z --cached --others --exclude-standard -- packages)
if [ "${#references[@]}" -gt 0 ]; then
  printf '%s\n' "${references[@]}" >&2
  fail "A client package refers to apps/api outside its generate script; the packages read the OpenAPI documents only."
fi

pnpm run typecheck:clients

echo "The client packages match the committed OpenAPI documents and type-check."
