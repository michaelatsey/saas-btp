import { describe, expect, it } from "vitest";

import { COMPANIES, type Company, PERSON, placeIn } from "../../src/features/example/companies";
import { findingsOn } from "../../src/features/example/findings";
import { ACTS, may, mayReportDone, sitesSeen } from "../../src/features/example/permissions";

const company = (slug: string) => COMPANIES.find((one) => one.slug === slug)!;
const [kouassi, lagune, abidjan] = ["kouassi-btp", "lagune-construction", "abidjan-travaux"].map(company);
const allowed = (where: Company) => ACTS.filter((act) => may(where, act));
/** Written here and not read from the code: the acts of the issue, that an owner and an administrator hold. */
const ALL = ["see-all-sites", "see-steering", "assign", "verify-and-close", "create-site", "set-site", "invite", "manage-company", "record-finding"];

describe("the companies of the example", () => {
  it("are the three the person works for, each with their place and its sites", () => {
    expect(PERSON).toBe("Awa Kouassi");
    expect(COMPANIES.map((one) => [one.name, placeIn(one), one.own, one.sites.map(({ name }) => name)])).toEqual([
      ["Kouassi BTP", "Propriétaire", true, ["Résidence Cocody", "Immeuble Yopougon", "Villas Bingerville"]],
      ["Lagune Construction", "Responsable sécurité, administrateur", false, ["Entrepôt Bassam", "Centre Koumassi"]],
      ["Abidjan Travaux", "Chef de chantier, collaborateur", false, ["Résidence Marcory", "École de Treichville", "Tour Plateau"]],
    ]);
  });

  it("have members, the person among them, each with a function", () => {
    for (const { members } of COMPANIES) {
      expect(members.map(({ name }) => name)).toContain(PERSON);
      expect(members.length).toBeGreaterThan(2);
      expect(members.every(({ job }) => job.length > 0)).toBe(true);
    }
  });
});

describe("what the person may do", () => {
  it("is everything for an owner and, at the start, for an administrator", () => {
    expect(allowed(kouassi)).toEqual(ALL);
    expect(allowed(lagune)).toEqual(ALL);
  });

  it("is, for a collaborator, only to record a constat", () => {
    expect(allowed(abidjan)).toEqual(["record-finding"]);
  });

  it("is, whatever the role, to say that a correction is done when it was given to them, and no other", () => {
    const given = (to: string) => ({ title: "Fermer la trémie", to, due: new Date() });
    for (const one of COMPANIES) {
      expect(mayReportDone(one, one.sites[0], given(PERSON))).toBe(true);
      for (const { name } of one.members.filter(({ name }) => name !== PERSON)) expect(mayReportDone(one, one.sites[0], given(name))).toBe(false);
    }
    // Nor on a site they do not see, nor on one of another company.
    expect(mayReportDone(abidjan, abidjan.sites[2], given(PERSON))).toBe(false);
    expect(mayReportDone(abidjan, kouassi.sites[0], given(PERSON))).toBe(false);
    // In the example's own constats, one correction awaits them.
    const open = findingsOn(new Date()).flatMap(({ id, company: slug, site, corrections }) => {
      const where = company(slug);
      return corrections.filter((one) => !one.closedAt && mayReportDone(where, where.sites.find((each) => each.slug === site)!, one)).map(() => id);
    });
    expect(open).toEqual(["A-1"]);
  });

  it("never holds on a site the person does not see, nor on one of another company", () => {
    const [marcory, , plateau] = abidjan.sites;
    expect(may(abidjan, "record-finding", marcory)).toBe(true);
    expect(may(abidjan, "record-finding", plateau)).toBe(false);
    expect(may(kouassi, "verify-and-close", kouassi.sites[0])).toBe(true);
    expect(may(kouassi, "verify-and-close", marcory)).toBe(false);
  });

  it("decides the sites listed: all of them, or theirs only", () => {
    expect(sitesSeen(kouassi)).toEqual(kouassi.sites);
    expect(sitesSeen(abidjan).map(({ name }) => name)).toEqual(["Résidence Marcory", "École de Treichville"]);
  });
});
