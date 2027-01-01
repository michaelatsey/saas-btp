// The calls of the founding page to the web application's server (BP-001 contract.md §6), and what each answer means
// for it. Nothing here writes a name in an address or a log.

/** For each of the two calls of an opening: above the 10 s the server gives the API. */
export const OPENING_LIMIT_MS = 15_000;

/** For a founding: the server ends its route within 31 s (ADR-ARCH-090 point 6). */
export const FOUNDING_LIMIT_MS = 35_000;

/** A company of the account. */
export type Company = { id: string; name: string };

export type Opening =
  | { kind: "form"; reference: string; author: string }
  /** The companies that the person was not shown: no form comes with them. */
  | { kind: "companies"; companies: Company[]; author: string }
  | { kind: "ended" }
  | { kind: "failed" };

/** The companies shown to an account by the founding page; without an `author`, by the page that the person comes from. */
export type ShownTo = { author?: string; ids: string[] };

/** Whether they count for this account, as far as the page knows. */
export const countsFor = (author: string, shown: ShownTo): boolean => shown.author === undefined || shown.author === author;

export type NameField = "organizationName" | "workspaceName";
export type FoundingRequest = { author: string; organizationId: string } & Record<NameField, string>;

/**
 * What came of a founding (ADR-ARCH-090 point 4). None but `founded` says anything of an earlier request that had no answer.
 * - `founded`: the company exists, under the name given, which an earlier request may have founded.
 * - `refused`: the names at fault.
 * - `in-use`: the reference is someone else's company's; the next one is to be asked (`askNext`).
 * - `contact`: the person's contact is to be confirmed.
 * - `ended`: the session is over.
 * - `another`: the request's author is not who is signed in; nothing was forwarded.
 * - `defect`: the same request would be refused again.
 * - `unconfirmed`: no answer, or one that says nothing.
 */
export type Founding =
  | { kind: "founded"; name: string }
  | { kind: "refused"; fields: NameField[] }
  | { kind: "in-use" }
  | { kind: "another" }
  | { kind: "contact" | "ended" | "defect" | "unconfirmed" };

const NAME_FIELDS: NameField[] = ["organizationName", "workspaceName"];

/** The statuses that have a meaning of their own, whatever their body. */
const REFUSALS: Partial<Record<number, "in-use" | "contact" | "ended" | "another">> = { 401: "ended", 403: "contact", 409: "in-use", 412: "another" };

type Answer = { status: number; body: Record<string, unknown> };

/** The answer, its JSON object read (empty when it has none, or when it was lost on the way); undefined without one within `limitMs`, or once `signal` is aborted. */
async function ask(path: string, limitMs: number, signal: AbortSignal, body?: object): Promise<Answer | undefined> {
  const wait = new AbortController();
  const stop = () => wait.abort();
  const timer = setTimeout(stop, limitMs);
  signal.addEventListener("abort", stop);
  if (signal.aborted) stop();
  try {
    const response = await fetch(path, {
      ...(body && { method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify(body) }),
      cache: "no-store",
      signal: wait.signal,
    });
    // A status that came keeps its meaning.
    const text = await response.text().catch(() => "");
    return { status: response.status, body: objectOf(text) };
  } catch {
    return undefined;
  } finally {
    clearTimeout(timer);
    signal.removeEventListener("abort", stop);
  }
}

function objectOf(text: string): Record<string, unknown> {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === "object" && value !== null ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

const isText = (value: unknown): value is string => typeof value === "string" && value !== "";

function companiesOf(value: unknown): Company[] | undefined {
  if (!Array.isArray(value) || value.length === 0) return undefined;
  const companies = value.map((item: Partial<Company> | null) => ({ id: item?.id, name: item?.name }));
  return companies.every((company): company is Company => isText(company.id) && isText(company.name)) ? companies : undefined;
}

/** What an opening says of the companies shown. */
const toldShown = (author: string, shown: ShownTo | undefined) => ({ shown: shown && countsFor(author, shown) ? shown.ids : [] });

/** Who is signed in, then what they may found with: asked whole each time, so that a change of person is seen. */
export async function askOpening(signal: AbortSignal, shown?: ShownTo): Promise<Opening> {
  const who = await ask("/bff/founding/author", OPENING_LIMIT_MS, signal);
  if (who?.status === 401) return { kind: "ended" };
  const author = who?.status === 200 ? who.body.author : undefined;
  if (!isText(author)) return { kind: "failed" };
  const opened = await ask("/bff/founding/opening", OPENING_LIMIT_MS, signal, { author, ...toldShown(author, shown) });
  return openingOf(opened, author);
}

/** The opening after a 409 on `refused`: the next reference, for the request's own author, or the companies not among `shown`. */
export async function askNext(refused: FoundingRequest, shown: ShownTo | undefined, signal: AbortSignal): Promise<Opening | { kind: "another" }> {
  const { author, organizationId: follows } = refused;
  const opened = await ask("/bff/founding/opening", OPENING_LIMIT_MS, signal, { author, ...toldShown(author, shown), follows });
  return opened?.status === 412 ? { kind: "another" } : openingOf(opened, author);
}

function openingOf(opened: Answer | undefined, author: string): Opening {
  if (opened?.status === 401) return { kind: "ended" };
  if (opened?.status !== 200) return { kind: "failed" };
  const companies = companiesOf(opened.body.organizations);
  if (companies) return { kind: "companies", companies, author };
  const { reference } = opened.body;
  return isText(reference) && opened.body.author === author ? { kind: "form", reference, author } : { kind: "failed" };
}

export async function sendFounding(request: FoundingRequest, signal: AbortSignal): Promise<Founding> {
  const answer = await ask("/bff/founding", FOUNDING_LIMIT_MS, signal, request);
  if (!answer) return { kind: "unconfirmed" };
  const { status } = answer;
  if (status === 201 || status === 200) {
    const { id, name } = answer.body;
    if (isText(id) && isText(name) && id.toLowerCase() === request.organizationId.toLowerCase()) return { kind: "founded", name };
  }
  if (status === 422) {
    const { errors } = answer.body;
    const named = typeof errors === "object" && errors !== null ? Object.keys(errors) : [];
    // A refusal of anything else is no word on the names.
    const fields = NAME_FIELDS.filter((field) => named.includes(field));
    if (fields.length > 0 && fields.length === named.length) return { kind: "refused", fields };
  }
  const refusal = REFUSALS[status];
  if (refusal) return { kind: refusal };
  return { kind: status >= 400 && status < 500 ? "defect" : "unconfirmed" };
}
