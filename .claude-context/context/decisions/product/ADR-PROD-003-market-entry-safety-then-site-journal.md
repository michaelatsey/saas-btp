# ADR-PROD-003 — Market entry through Safety, then the site journal; legal rationale corrected

Status: accepted
Date: 2026-12-24
Supersedes: ADR-PROD-001
Refs: issue #536; `docs/product/product-vision.md`; `docs/product/scope-phase-1.md`.

## Context

ADR-PROD-001 chose Safety as the market entry, placed Quality in increment 2, and rested part of its
rationale on Ivorian law. Two things changed on 2026-12-24.

The maintainer settled the product vision and the roadmap: after the pilot, companies are offered the
site journal and its daily report before Quality.

The legal rationale was checked and is partly wrong:

- "Law 2024-239" governs the professions of engineer and consulting engineer in construction. It is not
  the source of safety coordination on construction sites.
- The "possible administrative site closure" was not found for the obligations it was attached to.
- The "2026 bill" on site insurance was cited without a source. It has since become a law.
- The figures of its "quantified pain" (share of fatal accidents, productivity) carry no source.

## Decision

1. **The market is Côte d'Ivoire, and the entry is Safety.** Increment 1, the pilot, is safety on a
   site: constats, near misses and an audit on a fixed grid, driving corrective actions to their
   verified closure.
2. **The site journal comes next**, with its daily report: the first commercial version. Quality
   non-conformities, snag lists and subcontractors follow it. `scope-phase-1.md` holds the detail.
3. **The legal rationale is the one below.** No document states more than it does, and the product
   promises no legal compliance.

## Rationale

### Safety coordination

Code de la construction et de l'habitat, law n° 2019-576 of 26 June 2019 [1], read in extracts:

| Obligation | Who bears it | Condition | Article |
|---|---|---|---|
| A safety and health coordination, by an appointed coordinator | The project owner (maître d'ouvrage) appoints | Several companies or independent workers on the site, subcontractors included | 47, 49 |
| A coordination log (registre-journal) opened | The coordinator | The same | 53 |
| A general coordination plan | The project owner has the coordinator draw it up | Several companies, on a site subject to prior declaration or with listed high-risk work | 62 |
| A safety plan of its own, before starting | Each company, subcontractors included | The sites article 62 covers | 63 |
| A fine of 500,000 to 5,000,000 francs | The project owner who fails to appoint the coordinator, or to have the general plan or the later-interventions file established | — | 530 |

The fine found is the project owner's, not the construction company's. The company, which is the
product's customer, has the safety plan of article 63 to write; no penalty for it was found in the
extracts read. "Avoid the fine" is therefore not an argument to that company.

### Site insurance

Law n° 2026-385 of 19 June 2026 amends that code; it was published in the Journal officiel n° 67 of
20 August 2026, page 1706 [2]. Its five articles were read in an unofficial copy [3], consistent with
the government's statement on the bill, on 3 December 2025 [4]:

- article 236: every builder takes out, when the site opens, an all-risks site insurance and a ten-year
  liability insurance;
- article 237: the first covers the builder's liability during the works, and the bodily injuries of
  the workers on the site; a decree sets the categories of buildings and the terms;
- article 240: the owner of a building insures the damage its ruin causes to others.

It does not change safety coordination. It raises the stakes of a safe site for the construction
company; nothing read says that it requires, or rewards, a safety follow-up tool.

### Field and product

- As ADR-PROD-001 recorded, the work the product replaces is organized around safety: observation
  sheets, incident reports, action plans and dashboards, on paper and in spreadsheets. The pilot checks it.
- A constat carries a full lifecycle, so the pilot proves offline capture and the corrective action
  together, the two largest unknowns.
- The site journal reuses what the pilot records, and is written every day; Quality reuses the same
  corrective actions and stays cheap to add later.

### Not verified

- The thresholds and lists that decrees set, and the obligations of labour law.
- The official text of law n° 2026-385, its decree, and what an uninsured builder risks; any other change
  to the code since 2019.
- The figures of ADR-PROD-001, which this record does not take up.

A local lawyer's opinion is needed before any of this is used in front of a customer.

## Consequences

- Increment 2 is no longer Quality. An issue or a document that says so follows this record.
- ADR-ARCH-045 and ADR-ARCH-055 cite ADR-PROD-001 for the market, Côte d'Ivoire. That is unchanged:
  they are read with decision 1 here, and are not edited.
- The order stays revisable on what the pilot shows; the technical skeleton (offline capture, lifecycle,
  synchronization, dashboard) is the same in every domain.

## Alternatives considered

- **Quality in increment 2, as ADR-PROD-001 had it.** Rejected: the site journal reuses the pilot's
  records without a new lifecycle, and gives a reason to open the application every day.
- **The site journal first.** Rejected: it proves neither the corrective action nor its verification,
  the product's core.
- **Correct ADR-PROD-001 in place.** Rejected: an accepted record is superseded, never edited.

## References

1. Law n° 2019-576 of 26 June 2019: https://www.construction.gouv.ci/uploads/publications/17854239895.pdf
   (ministry of construction) and
   https://www.assnat.ci/IMG/pdf/loi_relative_au_code_de_la_construction.pdf (National Assembly).
2. Reference of law n° 2026-385, Centre national de documentation juridique:
   https://biblio.cndj.ci/search/textes?type=1&nature=8
3. Law n° 2026-385, unofficial copy:
   https://loidici.biz/2026/10/30/modifis-2026-du-code-de-la-construction-et-de-lhabitat/lois-article-par-article/plus-de-textes-de-lois/79293/naty/
4. Council of Ministers of 3 December 2025: https://www.gouv.ci/uploads/publications/176479487374.pdf

All read on 2026-12-24.
