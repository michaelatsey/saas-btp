// The API's founding references for the web application's tests (BP-001 contract.md §2 and §3): the references
// of each person and the companies they own under them. The unit tests answer with it as the API's stub, the
// screen tests over HTTP (e2e/stub-api.mjs). Never part of the application.

/** @typedef {{ id: string, name: string, status: string }} Company */
/** @typedef {{ status: number, body?: unknown }} Answer */

export function createFakeFoundingReferences() {
  /** The references of each person, in the order of their ranks. @type {Map<string, string[]>} */
  const references = new Map();
  /** @type {Map<string, Company & { owner: string }>} */
  const companies = new Map();

  /** @param {string} person */
  const referencesOf = (person) => {
    const found = references.get(person) ?? [];
    references.set(person, found);
    return found;
  };
  /** @param {string} person @param {string} id @returns {Company | null} */
  const owned = (person, id) => {
    const company = companies.get(id);
    return company?.owner === person ? { id, name: company.name, status: company.status } : null;
  };

  return {
    /** `POST /api/v1/founding-references`. @param {string} person @param {{ proposedId: string, follows?: string | null }} body @returns {Answer} */
    give(person, { proposedId, follows }) {
      const mine = referencesOf(person);
      let rank = mine.length - 1;
      if (follows) {
        const followed = mine.indexOf(follows);
        if (followed < 0) return { status: 422 };
        rank = followed + 1 < mine.length || owned(person, follows) ? followed + 1 : followed;
      }
      if (rank < 0) rank = 0;
      if (rank === mine.length) mine.push(proposedId);
      const previousOrganizations = mine.slice(0, rank).reverse().map((id) => owned(person, id)).filter((company) => company !== null);
      return { status: 200, body: { id: mine[rank], organization: owned(person, mine[rank]), previousOrganizations } };
    },
    /** A founding that commits. @param {string} person @param {string} id @param {string} name */
    commit(person, id, name) {
      companies.set(id, { id, name, status: "declared", owner: person });
    },
    /** `GET /api/v1/organizations/{id}`. @param {string} person @param {string} id @returns {Answer} */
    read(person, id) {
      const company = owned(person, id);
      return company ? { status: 200, body: company } : { status: 404 };
    },
    /**
     * A founding under a reference that identifies someone else's company: the next reference is recorded before the
     * 409 (contract.md §3). @param {string} person @param {string} id @param {string} replacementId @returns {Answer}
     */
    refuse(person, id, replacementId) {
      const mine = referencesOf(person);
      if (mine.indexOf(id) === mine.length - 1) mine.push(replacementId);
      return { status: 409, body: { title: "Conflict", status: 409 } };
    },
    /** Whether a company of anyone else is under it. @param {string} person @param {string} id */
    isOthers: (person, id) => companies.has(id) && companies.get(id)?.owner !== person,
    /** @param {string} person */
    hasReferences: (person) => referencesOf(person).length > 0,
    /** @param {string} person @param {string} id */
    isReference: (person, id) => referencesOf(person).includes(id),
    clear() {
      references.clear();
      companies.clear();
    },
  };
}
