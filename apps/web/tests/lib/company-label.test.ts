import { afterEach, describe, expect, it, vi } from "vitest";

import { apartOf, companiesOf, labelsOf, type NamedCompany } from "../../src/lib/company-label";

const A = "01900000-0000-7000-8000-0000aaaaaaa1";
const B = "01900000-0000-7000-8000-0000bbbbbbb2";
const C = "01900000-0000-7000-8000-0000ccccccc3";
/** Ends as `A` does. */
const LIKE_A = "01900000-0000-7000-9999-0000aaaaaaa1";

/** What each label says, in their order. */
const said = (companies: NamedCompany[]) => labelsOf(companies).map((label) => [label.name, apartOf(label)]);

afterEach(() => vi.unstubAllEnvs());

describe("the label of a company (ADR-ARCH-098 section 2)", () => {
  it("is its name alone while no other has it", () => {
    expect(said([{ id: A, name: "Kouassi BTP", workspace: "Chantier Nord" }, { id: B, name: "Lagune Construction" }])).toEqual([["Kouassi BTP", undefined], ["Lagune Construction", undefined]]);
  });

  it("adds the workspace's name when two names coincide, to those alone", () => {
    expect(said([{ id: A, name: "Kouassi BTP", workspace: "Nord" }, { id: B, name: "Kouassi BTP", workspace: "Sud" }, { id: C, name: "Lagune", workspace: "Est" }])).toEqual([["Kouassi BTP", "Nord"], ["Kouassi BTP", "Sud"], ["Lagune", undefined]]);
  });

  it("adds the date when the workspaces' names are the same too, in the browser's time zone", () => {
    const two = [{ id: A, name: "K", workspace: "Nord", createdAt: "2026-12-30T14:05:10Z" }, { id: B, name: "K", workspace: "Nord", createdAt: "2026-12-31T23:30:00Z" }];
    vi.stubEnv("TZ", "Africa/Abidjan");
    expect(said(two)).toEqual([["K", "Nord · Créée le 30/12/2026 à 14:05"], ["K", "Nord · Créée le 31/12/2026 à 23:30"]]);
    vi.stubEnv("TZ", "Europe/Paris");
    expect(said(two)[1]).toEqual(["K", "Nord · Créée le 01/01/2027 à 00:30"]);
  });

  it("ends with the reference when the minute is the same, or when a date that is needed is missing", () => {
    vi.stubEnv("TZ", "Africa/Abidjan");
    const at = (createdAt?: string) => ({ name: "K", workspace: "Nord", createdAt });
    expect(said([{ id: A, ...at("2026-12-30T14:05:10Z") }, { id: B, ...at("2026-12-30T14:05:50Z") }])).toEqual([["K", "Réf. aaaaaaa1"], ["K", "Réf. bbbbbbb2"]]);
    expect(said([{ id: A, ...at() }, { id: B, ...at() }])).toEqual([["K", "Réf. aaaaaaa1"], ["K", "Réf. bbbbbbb2"]]);
    expect(said([{ id: A, ...at("not a date") }, { id: B, ...at("2026-12-30T14:05:50Z") }])).toEqual([["K", "Réf. aaaaaaa1"], ["K", "Nord · Créée le 30/12/2026 à 14:05"]]);
  });

  it("ends with the reference when the workspace's name is missing, as on the founding page", () => {
    expect(said([{ id: A, name: "K" }, { id: B, name: "K" }, { id: C, name: "K", workspace: "Sud" }])).toEqual([["K", "Réf. aaaaaaa1"], ["K", "Réf. bbbbbbb2"], ["K", "Sud"]]);
  });

  it("gives the whole identifier when the ends coincide too", () => {
    expect(said([{ id: A, name: "K" }, { id: LIKE_A, name: "K" }, { id: B, name: "K" }])).toEqual([["K", `Réf. ${A}`], ["K", `Réf. ${LIKE_A}`], ["K", "Réf. bbbbbbb2"]]);
  });

  it("takes for the same two names that the eye cannot tell apart, and changes none", () => {
    expect(said([{ id: A, name: "Étanchéité  Sud" }, { id: B, name: "Étanchéité Sud".normalize("NFD") }])).toEqual([["Étanchéité  Sud", "Réf. aaaaaaa1"], ["Étanchéité Sud".normalize("NFD"), "Réf. bbbbbbb2"]]);
    expect(said([{ id: A, name: "Kouassi" }, { id: B, name: "KOUASSI" }])).toEqual([["Kouassi", undefined], ["KOUASSI", undefined]]);
  });
});

describe("the companies of the workspaces", () => {
  it("are there once each, in their order, under their own name or else a workspace's", () => {
    expect(
      companiesOf([
        { organizationId: A, name: "Nord", company: "Kouassi BTP" },
        { organizationId: B, name: "Rive sud" },
        { organizationId: A, name: "Sud", company: "Kouassi BTP" },
      ]),
    ).toEqual([
      { id: A, name: "Kouassi BTP", workspace: "Nord", workspaces: ["Nord", "Sud"] },
      { id: B, name: "Rive sud", workspace: "Rive sud", workspaces: ["Rive sud"] },
    ]);
  });

  it("are not told apart by a workspace when another of their workspaces has the same name", () => {
    const companies = companiesOf([
      { organizationId: A, name: "Nord", company: "K" },
      { organizationId: A, name: "Sud", company: "K" },
      { organizationId: B, name: "Sud", company: "K" },
      { organizationId: C, name: "Est", company: "K" },
    ]);
    expect(said(companies)).toEqual([["K", "Réf. aaaaaaa1"], ["K", "Réf. bbbbbbb2"], ["K", "Est"]]);
  });

  it("tells a company that could not be read from another that bears its workspace's name", () => {
    const companies = companiesOf([{ organizationId: A, name: "Kouadio BTP" }, { organizationId: B, name: "Kouadio BTP", company: "Kouadio BTP" }]);
    expect(said(companies)).toEqual([["Kouadio BTP", "Réf. aaaaaaa1"], ["Kouadio BTP", "Réf. bbbbbbb2"]]);
  });
});
