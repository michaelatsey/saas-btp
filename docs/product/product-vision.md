# Product vision

Status: decided by the maintainer on 2026-12-24.

This document says where the product is going and by which principles. What is built, and in which
order, is in `scope-phase-1.md`. Why the product enters its market through safety is in ADR-PROD-003.

---

## 1. Vision

A platform to run construction site operations, usable without a network. It enters its market through
safety, in Côte d'Ivoire, and can extend to other countries.

Its core is the same in every domain: a problem seen on the site becomes an action, with a person in
charge, a deadline, evidence and a verification.

---

## 2. Long-term domains

The four domains feed the same follow-up of actions and the same steering of the site.

| Domain | Covers |
|--------|--------|
| Safety and prevention | audits, constats, near misses, safety briefings (sensibilisations) |
| Quality and conformity | quality non-conformities, snag lists (réserves) |
| Site follow-up | site journal, headcount, reports |
| Resources and logistics | deliveries, stock, subcontractors |

This is a direction, not a commitment: a domain is built when `scope-phase-1.md` places it.

---

## 3. Principles

- **Offline first.** A site without a network is the normal case.
- **Fast on the site.** An Android phone, the photo first, little text.
- **Entered once.** A piece of information already recorded is reused, never typed again: the site
  journal takes up the constats and the actions of the day.
- **Ready for other countries, without building for them.** Language, time zone, phone numbers and
  currency are not hard-coded. No rule specific to a country is written before a real need.
- **No promise of legal compliance.** The product helps to keep evidence. It does not say that a
  company complies with the law, unless a local lawyer has validated the statement.
- **The future informs the architecture and justifies no early development.** A domain or a feature
  named here may weigh on a boundary or a name. It is never a reason to write code, a table or a setting
  that today's scope does not need.
