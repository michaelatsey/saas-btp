# ADR-ORG-013 — A reviewer reads its input from a file, and read markers show it read all of it

Status: accepted
Date: 2026-12-15
Supersedes: nothing. ADR-ORG-010, ADR-ORG-011 and ADR-ORG-012 stay in force; this decision
changes how an input reaches a reviewer and adds one condition to a valid output.
Refs: issue #446; parent #367; #371 (measures); ADR-ORG-004 §1; ADR-ORG-010 §5.

## Context
`/fix-issue` gave the `reviewer` subagent its input as its prompt, "the input file's content,
verbatim", and `.claude/agents/reviewer.md` told it "Your prompt holds the whole input". As the
delivery grew, the diff review's input reached tens of thousands of tokens, and the runs gave the
subagent the path of the input file instead, each declaring the departure: #315 (about 43k
tokens), #394, #395, #275 (about 200 KB), #273 (140 KB), #318, #417 (about 46k tokens), #426,
#277 (3,055 lines, about 73k tokens, in #450) and #319 (about 70k tokens, in #451). Frictions on
#371: https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7498913908,
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7526905435,
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7660703827,
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7713497216,
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7717410098,
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7731209211.

A rule the runs cannot follow is not a rule. Reading the file is what the runs did; what was
missing is evidence that the subagent read all of it. Its tools are Read, Glob and Grep, so it
cannot return a digest of the file. The second reviewer receives the whole input on its standard
input through `review.sh codex`.

## Decision

### 1. The input is a file
Every reviewer's input is a file in the run's scratch directory, outside the repository. The
`reviewer` subagent's prompt names that file and asks it to read all of it, in order, before
reviewing; the input is never pasted into the prompt, whatever its size. The second reviewer
keeps receiving its input file on its standard input.

### 2. Read markers
Once an input is complete, `review.sh mark` inserts random read markers into it, each on a line
of its own (`read-marker-` and ten digits), one after every 200 lines and one after the last,
and lists them in order in a markers file next to it. An input is marked once; an input that
changes is rebuilt and marked again.

### 3. The reviewer returns them
The output schema requires `read_markers`: every read marker of the input, in the order the input
gives them, and nothing else. A marker can only be known by reading the part of the input that
holds it.

### 4. Enforced without AI
`review.sh check --markers <markers file>` compares the output's `read_markers` with the markers
file; any difference (a marker missing, out of order or added) makes the output invalid, which
counts as one blocking finding (ADR-ORG-010 §5). `review.sh codex` applies the same comparison
when its input was marked.

### 5. Scope
The plan and diff reviews of `/fix-issue` and the issue breakdown review of `/deliver-bp`, which
applies the same procedure.

## Consequences
- The subagent's prompt stays small whatever the input's size, and the skill no longer asks for
  a step the runs could not perform.
- An output that skipped part of its input is refused mechanically, at the cost of one more
  field for each reviewer to fill; a reviewer that copies the markers without reading the
  content around them is not detected, as no mechanical check can detect it.
- The second reviewer returns the markers too, since the schema is shared and its strict mode
  requires every declared property (issue #436).

## Alternatives considered
- Keep pasting the input: the runs could not, at the sizes the delivery reaches.
- A digest of the input returned by the reviewer: the subagent has no tool to compute one.
- Split a review into several inputs: more calls and cycles, and findings that span two parts
  are lost.
- Trust the subagent's statement that it read the file: a claim, not evidence.
