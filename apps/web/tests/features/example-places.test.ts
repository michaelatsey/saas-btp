import { describe, expect, it } from "vitest";

import { entriesOf, isFold, MENU } from "../../src/components/menu-entries";
import { COMPANIES } from "../../src/features/example/companies";
import { sitesSeen } from "../../src/features/example/permissions";
import { address, leadsTo, menuOf, placeAt, titleOf } from "../../src/features/example/places";

const [kouassi, lagune, abidjan] = COMPANIES;
const words = (scope: Parameters<typeof menuOf>[0]) =>
  menuOf(scope).groups.map(({ title, items }) => [title, items.map((item) => (isFold(item) ? [item.label, item.entries.map(({ label }) => label)] : item.label))]);
const every = (scope: Parameters<typeof menuOf>[0]) => entriesOf({ ...MENU, ...menuOf(scope), company: [] });

const FIRST = [undefined, ["Vue d'ensemble", "Boîte de réception", "Mes tâches"]];
const SAFETY = ["Sécurité", ["Constats", "Actions correctives", "Audits et inspections", "Causeries sécurité"]];
const WORK = ["Opérations", ["Chantiers", SAFETY, "Journal de chantier", "Documents"]];
const WORK_ON_SITE = ["Opérations", [SAFETY, "Journal de chantier", "Documents"]];
const STEERING = ["Pilotage", ["Tableaux de bord", "Rapports"]];

describe("the menu holds exactly what the person may use", () => {
  it("on all the sites of a company", () => {
    const whole = [FIRST, WORK, STEERING, ["Organisation", ["Informations", "Membres et équipes", "Rôles", "Réglages"]]];
    expect(words({ company: kouassi })).toEqual(whole);
    expect(words({ company: lagune })).toEqual(whole);
    expect(words({ company: abidjan })).toEqual([FIRST, WORK]);
  });

  it("on one site", () => {
    const whole = [FIRST, WORK_ON_SITE, STEERING, ["Ce chantier", ["Équipe du chantier", "Réglages du chantier"]]];
    for (const company of [kouassi, lagune]) for (const site of company.sites) expect(words({ company, site })).toEqual(whole);
    for (const site of sitesSeen(abidjan)) expect(words({ company: abidjan, site })).toEqual([FIRST, WORK_ON_SITE, ["Ce chantier", ["Équipe du chantier"]]]);
  });

  it("and each entry's address opens its page, in the same place, with what it is for", () => {
    for (const company of COMPANIES) for (const site of [undefined, ...sitesSeen(company)]) {
      const entries = every({ company, site });
      expect(new Set(entries.map(({ path }) => path)).size).toBe(entries.length);
      for (const entry of entries) {
        const place = placeAt(entry.path);
        expect([place.refused, place.company, place.site, place.entry?.label], entry.path).toEqual([undefined, company, site, entry.label]);
        expect(entry.state).toBe("coming");
        expect(entry.sentence, entry.path).toMatch(/\.$/);
        expect(entry.lines?.length, entry.path).toBeGreaterThanOrEqual(2);
      }
    }
  });

  it("leaves the product's own list as it is", () => {
    expect(entriesOf(MENU).some(({ path }) => path.startsWith("/exemple"))).toBe(false);
    expect(MENU.example.path).toBe(address({ company: kouassi }));
  });
});

describe("an address", () => {
  it("holds the company and the site", () => {
    expect(address({ company: kouassi })).toBe("/exemple/kouassi-btp");
    expect(address({ company: kouassi, site: kouassi.sites[0] }, "/constats")).toBe("/exemple/kouassi-btp/chantiers/residence-cocody/constats");
    expect(placeAt("/exemple/kouassi-btp/chantiers")).toMatchObject({ company: kouassi, site: undefined, entry: { label: "Chantiers" } });
    expect(placeAt("/exemple/kouassi-btp/chantiers/residence-cocody")).toMatchObject({ site: kouassi.sites[0], entry: { label: "Vue d'ensemble" } });
  });

  it("of a site that is not theirs answers as one that does not exist, and gives nothing of it", () => {
    const refused = placeAt("/exemple/abidjan-travaux/chantiers/tour-plateau/constats");
    expect(refused).toEqual(placeAt("/exemple/abidjan-travaux/chantiers/inconnu/constats"));
    expect(refused).toEqual({ company: abidjan, refused: "site" });
    expect(titleOf(refused)).toBe("Page non accessible");
  });

  it("of an entry they may not use is refused, without the entry", () => {
    const pages = ["/tableaux-de-bord", "/rapports", "/informations", "/membres", "/roles", "/reglages", "/chantiers/residence-marcory/rapports", "/chantiers/residence-marcory/reglages-du-chantier"];
    for (const page of pages) {
      const place = placeAt(`/exemple/abidjan-travaux${page}`);
      expect([place.refused, place.entry, place.page], page).toEqual(["page", undefined, undefined]);
      expect(titleOf(place)).toBe("Page non accessible");
    }
  });

  it("that leads nowhere says so", () => {
    for (const path of ["/exemple", "/exemple/autre", "/exemple/kouassi-btp/autre", "/exemple/kouassi-btp/constats/1", "/exemple/kouassi-btp/chantiers/residence-cocody/membres", "/exemple/kouassi-btp/equipe-du-chantier"]) {
      expect(placeAt(path).refused, path).toBe("unknown");
      expect(titleOf(placeAt(path))).toBe("Page introuvable");
    }
  });
});

describe("a choice", () => {
  const from = (path: string, to: Parameters<typeof leadsTo>[1]) => leadsTo(placeAt(path), to);
  const [cocody, yopougon] = kouassi.sites;

  it("of a site keeps the page when it exists there", () => {
    expect(from("/exemple/kouassi-btp/chantiers/residence-cocody/constats", { company: kouassi, site: yopougon })).toBe("/exemple/kouassi-btp/chantiers/immeuble-yopougon/constats");
    expect(from("/exemple/kouassi-btp/constats", { company: kouassi, site: cocody })).toBe("/exemple/kouassi-btp/chantiers/residence-cocody/constats");
    expect(from("/exemple/kouassi-btp/chantiers/residence-cocody/constats", { company: kouassi })).toBe("/exemple/kouassi-btp/constats");
    expect(from("/exemple/kouassi-btp/chantiers/residence-cocody/equipe-du-chantier", { company: kouassi, site: yopougon })).toBe("/exemple/kouassi-btp/chantiers/immeuble-yopougon/equipe-du-chantier");
  });

  it("of a site leads to « Vue d'ensemble » otherwise", () => {
    for (const page of ["/chantiers", "/membres", "/autre", ""]) {
      expect(from(`/exemple/kouassi-btp${page}`, { company: kouassi, site: cocody }), page).toBe("/exemple/kouassi-btp/chantiers/residence-cocody");
    }
    expect(from("/exemple/kouassi-btp/chantiers/residence-cocody/equipe-du-chantier", { company: kouassi })).toBe("/exemple/kouassi-btp");
  });

  it("of a company leads to all its sites, on the same page when the person may use it there", () => {
    expect(from("/exemple/kouassi-btp/chantiers/residence-cocody/constats", { company: abidjan })).toBe("/exemple/abidjan-travaux/constats");
    expect(from("/exemple/kouassi-btp/rapports", { company: lagune })).toBe("/exemple/lagune-construction/rapports");
    expect(from("/exemple/kouassi-btp/rapports", { company: abidjan })).toBe("/exemple/abidjan-travaux");
    expect(from("/exemple/abidjan-travaux/chantiers/tour-plateau/constats", { company: kouassi })).toBe("/exemple/kouassi-btp");
  });
});
