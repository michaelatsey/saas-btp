import { describe, expect, it } from "vitest";

import { COMPANIES } from "../../src/features/example/companies";
import { type Finding, findingsOn, isLate } from "../../src/features/example/findings";

const DAY = 24 * 60 * 60 * 1000;
const TODAY = new Date("2027-03-01T09:00:00Z");
const DAYS = [TODAY, new Date("2028-02-29T23:59:59Z"), new Date("2031-12-31T00:00:00Z")];

const SITES = COMPANIES.flatMap(({ slug, sites }) => sites.map((site) => `${slug}/${site.slug}`));
const members = (finding: Finding) => COMPANIES.find(({ slug }) => slug === finding.company)?.members.map(({ name }) => name) ?? [];

/** What breaks the rules of docs/product/scope-phase-1.md 4.6, or of the constat's own description. */
function broken(finding: Finding, today = TODAY): string[] {
  const { company, site, type, severity, state, photos, corrections, observedAt, by } = finding;
  const open = corrections.filter(({ closedAt }) => !closedAt);
  return [
    SITES.filter((one) => one === `${company}/${site}`).length !== 1 && "not on one site",
    state === "resolved" && type === "accident" && corrections.length === 0 && "an accident resolved without a correction",
    state === "resolved" && open.length > 0 && "resolved with a correction still open",
    severity === "critical" && photos < 1 && "critical without a photo",
    state === "in-progress" && open.length === 0 && "in progress with nothing to do",
    state === "pending" && corrections.length > 0 && "pending with a correction given",
    observedAt > today && "observed in the future",
    corrections.some(({ closedAt }) => closedAt && (closedAt < observedAt || closedAt > today)) && "closed at an impossible date",
    [by, ...corrections.map(({ to }) => to)].some((name) => !members(finding).includes(name)) && "a person who is not of the company",
  ].filter((defect) => defect !== false);
}

describe("the constats of the example", () => {
  it("are about fifteen, each with its own identifier", () => {
    const findings = findingsOn(TODAY);
    expect(findings.length).toBeGreaterThanOrEqual(13);
    expect(findings.length).toBeLessThanOrEqual(17);
    expect(new Set(findings.map(({ id }) => id)).size).toBe(findings.length);
  });

  it("show every type, every severity and every state", () => {
    const seen = (key: "type" | "severity" | "state") => [...new Set(findingsOn(TODAY).map((finding) => finding[key]))].sort();
    expect(seen("type")).toEqual(["accident", "dangerous-situation", "incident"]);
    expect(seen("severity")).toEqual(["critical", "major", "minor"]);
    expect(seen("state")).toEqual(["in-progress", "pending", "resolved"]);
  });

  it.each(DAYS)("keep the rules of the product, whatever the day: %s", (today) => {
    expect(findingsOn(today).flatMap((finding) => broken(finding, today).map((defect) => `${finding.id}: ${defect}`))).toEqual([]);
  });

  it("are late on whatever day they are read, and only when a correction is still open", () => {
    const late = (today: Date) => findingsOn(today).filter((finding) => isLate(finding, today)).map(({ id }) => id);
    expect(late(TODAY).length).toBeGreaterThan(0);
    for (const today of DAYS) expect(late(today)).toEqual(late(TODAY));
    expect(findingsOn(TODAY).filter(({ state }) => state === "resolved").some((finding) => isLate(finding, TODAY))).toBe(false);
  });

  it("are refused by these rules when one is broken", () => {
    const good: Finding = {
      id: "x", company: "kouassi-btp", site: "residence-cocody", type: "accident", severity: "critical", state: "resolved", title: "", place: "",
      by: "Awa Kouassi", observedAt: new Date(TODAY.getTime() - 5 * DAY), photos: 1,
      corrections: [{ title: "", to: "Awa Kouassi", due: TODAY, closedAt: new Date(TODAY.getTime() - DAY) }],
    };
    expect(broken(good)).toEqual([]);
    expect(broken({ ...good, site: "entrepot-bassam" })).toEqual(["not on one site"]);
    expect(broken({ ...good, corrections: [] })).toEqual(["an accident resolved without a correction"]);
    expect(broken({ ...good, corrections: [{ ...good.corrections[0], closedAt: undefined }] })).toEqual(["resolved with a correction still open"]);
    expect(broken({ ...good, photos: 0 })).toEqual(["critical without a photo"]);
    expect(broken({ ...good, observedAt: new Date(TODAY.getTime() + DAY), corrections: [{ ...good.corrections[0], closedAt: undefined }], state: "in-progress" })).toEqual(["observed in the future"]);
  });
});
