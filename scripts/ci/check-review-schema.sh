#!/usr/bin/env bash
#
# Checks the review output schema against the rules of OpenAI's Structured Outputs strict mode,
# which `review.sh codex` relies on (`--output-schema`): every object that declares properties
# sets "additionalProperties": false and lists exactly those properties in "required"; an
# optional value is a required property whose type admits null (OpenAI, "Structured model
# outputs", "All fields must be required" and "additionalProperties: false must always be set
# in objects": https://developers.openai.com/api/docs/guides/structured-outputs). A schema that
# breaks them makes every second review exit 6 (issue #436).
#
#   bash scripts/ci/check-review-schema.sh [<schema.json>]   # from the repository root
#
# Exit: 0 conforms; 1 an object breaks a rule, each named on stdout; 2 usage or unreadable file.

set -euo pipefail

schema="${1:-plugins/agent-delivery/skills/fix-issue/review-output.schema.json}"
[ $# -le 1 ] || { echo "usage: check-review-schema.sh [<schema.json>]" >&2; exit 2; }
[ -f "$schema" ] || { echo "check-review-schema: no such file: $schema" >&2; exit 2; }
jq -e . "$schema" > /dev/null 2>&1 || { echo "check-review-schema: not a JSON document: $schema" >&2; exit 2; }

problems="$(jq -r '
  [([], paths(objects)) as $p | getpath($p) as $o
   | select($o | has("properties") and (.properties | type) == "object")
   | ($o.properties | keys) as $k | (($o.required // []) | sort) as $r
   | ($p | map(tostring) | join("/") | if . == "" then "(root)" else . end) as $at
   | (if $o.additionalProperties != false
        then "\($at): additionalProperties is \($o.additionalProperties | tojson), not false" else empty end),
     (($k - $r)[] | "\($at): property \"\(.)\" is declared but not required"),
     (($r - $k)[] | "\($at): \"\(.)\" is required but not declared")
  ] | .[]' "$schema")"

if [ -n "$problems" ]; then
  printf '%s\n' "$problems"
  echo "check-review-schema: $schema breaks the strict-mode rules ($(grep -c . <<< "$problems") problem(s))"
  exit 1
fi
echo "check-review-schema: $schema conforms"
