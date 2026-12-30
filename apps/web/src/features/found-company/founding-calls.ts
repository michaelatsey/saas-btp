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
  | { kind: "companies"; companies: Company[] }
  | { kind: "ended" }
  | { kind: "failed" };

export type NameField = "organizationName" | "workspaceName";
export type FoundingRequest = { author: string; organizationId: string } & Record<NameField, string>;

/** `founded`: the company exists, under the name given, which an earlier request may have founded. `refused`: the names at fault. */
export type Founding = { kind: "founded"; name: string } | { kind: "refused"; fields: NameField[] } | { kind: "unconfirmed" };

const NAME_FIELDS: NameField[] = ["organizationName", "workspaceName"];

type Answer = { status: number; body: Record<string, unknown> };

/** The answer, its JSON object read (empty when it has none); undefined without one within `limitMs`, or once `signal` is aborted. */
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
    const text = await response.text();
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

/** Who is signed in, then what they may found with: asked whole each time, so that a change of person is seen. */
export async function askOpening(signal: AbortSignal): Promise<Opening> {
  const who = await ask("/bff/founding/author", OPENING_LIMIT_MS, signal);
  if (who?.status === 401) return { kind: "ended" };
  const author = who?.status === 200 ? who.body.author : undefined;
  if (!isText(author)) return { kind: "failed" };
  const opened = await ask("/bff/founding/opening", OPENING_LIMIT_MS, signal, { author, shown: [] });
  if (opened?.status === 401) return { kind: "ended" };
  if (opened?.status !== 200) return { kind: "failed" };
  const companies = companiesOf(opened.body.organizations);
  if (companies) return { kind: "companies", companies };
  const { reference } = opened.body;
  return isText(reference) && opened.body.author === author ? { kind: "form", reference, author } : { kind: "failed" };
}

export async function sendFounding(request: FoundingRequest, signal: AbortSignal): Promise<Founding> {
  const answer = await ask("/bff/founding", FOUNDING_LIMIT_MS, signal, request);
  if (answer?.status === 201 || answer?.status === 200) {
    const { id, name } = answer.body;
    if (isText(id) && isText(name) && id.toLowerCase() === request.organizationId.toLowerCase()) return { kind: "founded", name };
  }
  if (answer?.status === 422) {
    const { errors } = answer.body;
    const named = typeof errors === "object" && errors !== null ? Object.keys(errors) : [];
    // A refusal of anything else is no word on the names.
    const fields = NAME_FIELDS.filter((field) => named.includes(field));
    if (fields.length > 0 && fields.length === named.length) return { kind: "refused", fields };
  }
  return { kind: "unconfirmed" };
}
