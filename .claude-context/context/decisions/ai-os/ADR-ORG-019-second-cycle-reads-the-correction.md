# ADR-ORG-019 — The second reviewer's second cycle at the diff review reads the correction

Status: accepted
Date: 2026-12-25
Supersedes: nothing. Completes ADR-ORG-010 §4 and ADR-ORG-011 §1, for the second reviewer's second
cycle at the diff review only.
Refs: issue #543; parent #367; #371 (measures); #478; ADR-ORG-004; ADR-ORG-010; ADR-ORG-011;
ADR-ORG-016.

## Context
ADR-ORG-010 §4 says that the second cycle verifies and is not a second full review, yet
`/fix-issue` gives it the whole diff again. From 2026-12-01 to 2026-12-24, over 245 calls to the
second reviewer, second cycles took 35 % of its tokens: 21 % at the diff review, 14 % at the plan
review. Its weekly allowance ran out in December and stopped every run. On #478 the second
reviewer approved the first cycle and found a P1 in the second: calling it only when it had an
open finding would have missed it.

## Decision
1. **When it is called.** The second reviewer is called in the second cycle whenever the diff
   differs from the one it read in the first. A script compares the two; nobody's judgement
   replaces it. When nothing changed, its first output stands if it approved with nothing left open.
2. **What it reads.** The issue; its own unresolved findings and obligations, with what the author
   changed for each; the difference between the version it read and the current one; the list of
   the files of the whole diff; the latest verification output. It can read the rest in its copy
   of the work tree.
3. **How the first version is kept.** A script records the content of the diff when the first
   cycle's input is built, new files included, outside the work tree and without a commit, and
   computes the difference from it.
4. **When it reads the whole diff again.** The script gives the full input, as today, in each of
   these cases: the first output was invalid; a P0 was found by either reviewer; the correction
   touches a file of a critical area, a sensitive area or a protected path that was not in the
   first diff; the diff touches a critical area that the strongest level has not read; the
   correction changes a binary file; `main` moved under the branch since; the difference is larger
   than half of the first diff; nothing changed, but its first output left a point open; the first
   version, the profile or the other reviewer's first output is missing or cannot be read.
5. **What it must still say.** One resolution per identifier, then the regressions of the
   revision, and any material defect it finds, whatever its place (ADR-ORG-010 §4).
6. **The other reviewer is unchanged.** The `reviewer` subagent reads the whole diff in both
   cycles, so the final version is read in full by one reviewer.
7. **Which input was given** (correction or whole, and the rule that decided) is printed, kept in
   the run record and named in the pull request.

### Scope
The diff review of `/fix-issue`, second cycle, second reviewer. The first cycle, the plan review,
whose second cycle reads a short text, and the issue breakdown review are unchanged. Which model
answers is the plugin's, from the critical areas of the profile (issue #543). It applies from
agent-delivery 1.21.0, pinned with this record.

## Consequences
- A regression in unchanged code caused by the correction is found by the second reviewer only if
  it opens that code: the cost accepted, limited by 4 and by 6.
- The levels of models change in the same release, so December's median (68,500 tokens) alone proves
  nothing. The first ten corrections are compared with the whole inputs of the same level: tokens
  per call, blocking findings per call, defects that escaped to `main`. The rule is withdrawn if a
  defect escapes that the whole diff would have shown, or if the gain is under a third.

## Alternatives considered
- Call it only when it has an open finding: refuted by #478.
- Keep an approval when the author says the change is harmless: the author would judge its own
  work.
- The same rule for both reviewers: nobody would read the final version in full.
