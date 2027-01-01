import { describe, expect, it } from "vitest";

import { addressOf, COMPANY, companyIn, isCompanyId, templateOf } from "../../src/lib/company-address";
import { companyOf } from "../support/fake-identifiers.mjs";

const ID = companyOf("one");

it("knows a company's identifier by its canonical form, and nothing else", () => {
  expect(isCompanyId(ID)).toBe(true);
  for (const other of [ID.toUpperCase(), ID.replaceAll("-", ""), `${ID} `, `${ID}\n`, `{${ID}}`, "new", "", undefined, 1]) expect(isCompanyId(other), String(other)).toBe(false);
});

describe("the company in an address", () => {
  it.each([
    [`/companies/${ID}`, ID, COMPANY],
    [`/companies/${ID}/safety/constats`, ID, `${COMPANY}/safety/constats`],
    ["/companies/not-an-identifier/sites", "not-an-identifier", `${COMPANY}/sites`],
    ["/companies/new/sites", "new", `${COMPANY}/sites`],
    // The founding page, and what is above the companies.
    ["/companies/new", undefined, "/companies/new"],
    ["/companies", undefined, "/companies"],
    ["/account/companies", undefined, "/account/companies"],
    ["/", undefined, "/"],
  ])("%s", (path, company, template) => {
    expect(companyIn(path)).toBe(company);
    expect(templateOf(path)).toBe(template);
    if (company) expect(addressOf(template, company)).toBe(path);
  });
});

it("leaves an address without a company as it is", () => {
  expect(addressOf("/inbox", ID)).toBe("/inbox");
});
