import { createHash } from "node:crypto";

/** An identifier in the API's form, always the same for the same words: a UUIDv7 in lower case. @param {string} words */
export function identifierOf(words) {
  const hex = createHash("sha256").update(words).digest("hex");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-7${hex.slice(13, 16)}-8${hex.slice(17, 20)}-${hex.slice(20, 32)}`;
}

/**
 * The company of one of the stub's people (`e2e/stub-api.mjs`), by its place in their list. Those of "alike-ends" end with the
 * same characters, as two identifiers may. @param {string} person
 */
export const companyOf = (person, index = 0) => {
  const id = identifierOf(`company of ${person}, ${index}`);
  return person === "alike-ends" ? id.slice(0, -8) + "5a3e77e5" : id;
};

/** The workspace of one of the stub's people, by its place in their list. @param {string} person */
export const workspaceOf = (person, index = 0) => identifierOf(`workspace of ${person}, ${index}`);
