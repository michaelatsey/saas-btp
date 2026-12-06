# AI OS — Method (career asset)

> This is the only file meant to GROW as work is done. It captures the reusable
> methodology of building software as a one-person AI-augmented company.
> It is the artifact sold later as consulting/training. Write it for an outside
> reader who wants to augment their own company.
>
> Rule: after each meaningful AI OS step (new agent, new tool connection, new
> automation), add an entry here — what was done, why, what worked, what failed.

---

## 0. How to read this

Each section below fills in as the corresponding palier is reached
(see ai-os-roadmap.md). Empty sections are intentional placeholders, not gaps.

---

## 1. Agent design

How agents are defined, scoped, and invoked. An agent is added under `.claude/agents/`
when a workflow needs one; no template is kept.

(to be filled — Palier 1)

---

## 2. The hub (Notion)

How Notion is used as the single source of truth: structure, what lives where,
how agents read from and write to it.

(to be filled — Palier 1)

---

## 3. Tool connections (agencement)

One subsection per connection, added when the connection is built:

- Notion -> Claude Code
- Claude Code -> Git
- Spec -> Figma (replaced by ADR-ARCH-063: no design tool; kept as history)
- Figma -> code (replaced by ADR-ARCH-063: screens are built from shadcn/ui against
  `design/field-interface-rules.md`; kept as history)
- n8n orchestration

(to be filled incrementally — Paliers 1 to 5)

---

## 4. When to split an agent

Heuristics and real examples of role extraction (the trigger, the before/after).

(to be filled — Palier 2)

---

## 5. When to automate (n8n)

The "done 5 times by hand" rule in practice: what was automated, the manual
baseline, the failure modes encountered.

(to be filled — Palier 5)

---

## 6. Lessons (what would I tell another founder)

Running list of transferable lessons — the spine of the future offering.

(to be filled — ongoing)
