// How a company is named wherever the product names one: the three steps of ADR-ARCH-098 section 2 (BP006-R5).

/** What a label is made from, all of it from the person's own reads. */
export type NamedCompany = {
  id: string;
  /** Its own name, or its workspace's when it could not be read. */
  name: string;
  workspace?: string;
  /** Every one of its workspaces that the person enters, when there are several. */
  workspaces?: string[];
  /** An instant, once the API gives it. */
  createdAt?: string;
};

/** `name` may be cut where room is short; `workspace` and `mark`, which tell the company from others of that name, never are. */
export type CompanyLabel = { id: string; name: string; workspace?: string; mark?: string };

/** What tells the company from others of the same name, when there are some. */
export const apartOf = ({ workspace, mark }: CompanyLabel): string | undefined => [workspace, mark].filter((part) => part !== undefined).join(" · ") || undefined;

/** As the eye reads it: neither the white space nor the form of the accents tells two names apart. */
const seen = (name: string) => name.normalize("NFC").trim().replace(/\s+/g, " ");
const sameSeen = (one: string | undefined, other: string | undefined) => one !== undefined && other !== undefined && seen(one) === seen(other);

const END_LENGTH = 8;
const endOf = (id: string) => id.slice(-END_LENGTH);

/** « Créée le 30/12/2026 à 14:05 », in the browser's time zone. */
function created(instant: string | undefined): string | undefined {
  const date = new Date(instant ?? "");
  if (Number.isNaN(date.getTime())) return undefined;
  const day = date.toLocaleDateString("fr-FR", { day: "2-digit", month: "2-digit", year: "numeric" });
  return `Créée le ${day} à ${date.toLocaleTimeString("fr-FR", { hour: "2-digit", minute: "2-digit" })}`;
}

/** The labels of all the companies of a person, in their order: no two are the same. */
export function labelsOf(companies: readonly NamedCompany[]): CompanyLabel[] {
  return companies.map(({ id, name, workspace, workspaces = workspace === undefined ? [] : [workspace], createdAt }) => {
    const alike = companies.filter((other) => other.id !== id && sameSeen(other.name, name));
    if (alike.length === 0) return { id, name };
    if (workspace !== undefined) {
      // One workspace of the same name in both is enough: « Mes entreprises » has a line for each.
      const still = alike.filter((other) => (other.workspaces ?? [other.workspace]).some((theirs) => workspaces.some((own) => sameSeen(theirs, own))));
      if (still.length === 0) return { id, name, workspace };
      const mark = created(createdAt);
      if (mark !== undefined && still.every((other) => created(other.createdAt) !== mark)) return { id, name, workspace, mark };
    }
    return { id, name, mark: `Réf. ${alike.some((other) => endOf(other.id) === endOf(id)) ? id : endOf(id)}` };
  });
}

type WorkspaceNames = { organizationId: string; name: string; company?: string };

/** The companies of a person's workspaces, once each, in the order of their first workspace. */
export function companiesOf(workspaces: readonly WorkspaceNames[]): (NamedCompany & { workspaces: string[] })[] {
  return [...new Set(workspaces.map(({ organizationId }) => organizationId))].map((id) => {
    const own = workspaces.filter(({ organizationId }) => organizationId === id);
    const [{ name: workspace, company }] = own;
    return { id, name: company ?? workspace, workspace, workspaces: own.map(({ name }) => name) };
  });
}
