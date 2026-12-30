"use client";

import { ChevronRight, RefreshCw } from "lucide-react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { type ReactNode, useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { flushSync } from "react-dom";

import { pauseInBrowser } from "@/components/guarded-read";
import { useReturn } from "@/components/hooks/use-return";
import { Mark } from "@/components/mark";
import { PageTitle } from "@/components/page-title";
import { ShownText } from "@/components/shown-text";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { Button, buttonVariants } from "@/components/ui/button";
import { measureName, sameName } from "@/lib/declared-name";
import { PRODUCT_NAME } from "@/lib/product";
import { cn } from "@/lib/utils";

import { tellFounded } from "./founded-message";
import { askOpening, type Company, type FoundingRequest, type Opening, sendFounding } from "./founding-calls";
import { type FormState, FoundingForm, nameError, type NameErrors, type Names, NO_NAMES } from "./founding-form";
import { SeenProduct } from "./seen-product";

const ENTERING = "Ouverture de votre entreprise";

/** Before the opening is asked again, by the number of failures in a row; the last one for all that follow. */
const AGAIN_MS = [2000, 4000, 8000, 16_000, 30_000];

/** What the page shows. The names typed are there for `form` alone. */
type Shown =
  /** The opening is asked, `failed` once it has failed, `trying` while it is asked again. */
  | { kind: "opening"; failed: boolean; trying: boolean }
  | { kind: "ended" }
  | { kind: "companies"; companies: Company[] }
  | { kind: "form"; reference: string; author: string }
  /** An earlier request had founded the company, under another name than the one sent. */
  | { kind: "earlier"; company: string; notFounded: string; companies: Company[] }
  | { kind: "entering" };

/** The earlier founding to tell of, until the person leaves the page: its company, and the name that was not founded. */
type Settled = { id: string; notFounded: string };

const FIRST: Shown = { kind: "opening", failed: false, trying: true };
const NO_ERRORS: NameErrors = {};

/** What to show of an opening: the form, or the companies, with what is to be said of the one that an earlier request had founded. */
function told(opening: Extract<Opening, { kind: "form" | "companies" }>, earlier: Settled | undefined): Shown {
  if (opening.kind !== "companies" || !earlier) return opening;
  const company = opening.companies.find(({ id }) => id.toLowerCase() === earlier.id.toLowerCase());
  return company ? { kind: "earlier", company: company.name, notFounded: earlier.notFounded, companies: opening.companies } : opening;
}

type Parts = {
  signOut: ReactNode;
  account: ReactNode;
  /** What signing out answered. */
  message: ReactNode;
  /** The account's place in the product seen. */
  seenAccount: ReactNode;
  /** Shown when the person's session turns out to be over. */
  sessionEnded: ReactNode;
};

/**
 * Where a person founds their company (BP-001 TSK-1 and TSK-2, ADR-ARCH-090). What is typed is in this component's
 * memory and in the fields, nowhere else: it goes with the page, whether the document leaves or Next.js keeps the page
 * hidden, and once the company is founded. Coming back begins with a new opening.
 */
export function FoundingPage({ signOut, account, message, seenAccount, sessionEnded }: Parts) {
  const router = useRouter();
  const [shown, setShown] = useState<Shown>(FIRST);
  const [names, setNames] = useState<Names>(NO_NAMES);
  const [errors, setErrors] = useState<NameErrors>(NO_ERRORS);
  const [state, setState] = useState<FormState>("editing");
  /** One more for each opening to begin anew. */
  const [visit, setVisit] = useState(0);
  const pause = useRef<AbortController>(undefined);
  /** The one submission in flight, and the request that went without an answer. */
  const flight = useRef<AbortController>(undefined);
  const sent = useRef<FoundingRequest>(undefined);
  /** The openings being asked, one after the other. */
  const asking = useRef<AbortController>(undefined);
  const earlier = useRef<Settled>(undefined);

  const forget = useCallback(() => {
    flight.current?.abort();
    flight.current = undefined;
    sent.current = undefined;
    earlier.current = undefined;
    setShown(FIRST);
    setNames(NO_NAMES);
    setErrors(NO_ERRORS);
    setState("editing");
  }, []);

  // Next.js undoes the effects of a page it keeps hidden. An answer that comes later finds its request given up.
  useLayoutEffect(() => forget, [forget]);
  useEffect(() => {
    // The browser may keep the document as it is at this instant.
    const leave = () => flushSync(forget);
    const back = (event: PageTransitionEvent) => event.persisted && setVisit((now) => now + 1);
    window.addEventListener("pagehide", leave);
    window.addEventListener("pageshow", back);
    return () => {
      window.removeEventListener("pagehide", leave);
      window.removeEventListener("pageshow", back);
    };
  }, [forget]);

  useEffect(() => {
    const left = (asking.current = new AbortController());
    const open = async () => {
      for (let failures = 0; ; ) {
        const opening = await askOpening(left.signal);
        if (left.signal.aborted) return;
        if (opening.kind === "form" || opening.kind === "companies") return setShown(told(opening, earlier.current));
        // Once the session is known to be over, an opening that fails says nothing more.
        setShown((now) => (opening.kind === "ended" || now.kind === "ended" ? { kind: "ended" } : { kind: "opening", failed: true, trying: false }));
        const wait = (pause.current = new AbortController());
        // `AbortSignal.any` is missing from browsers that Next.js supports.
        const stop = () => wait.abort();
        left.signal.addEventListener("abort", stop);
        await pauseInBrowser(AGAIN_MS[Math.min(failures++, AGAIN_MS.length - 1)], wait.signal);
        left.signal.removeEventListener("abort", stop);
        if (left.signal.aborted) return;
        setShown((now) => (now.kind === "ended" ? now : { kind: "opening", failed: true, trying: true }));
      }
    };
    void open();
    return () => left.abort();
  }, [visit]);

  // What the API says of the person is shown only from an opening asked since they came back to the tab, as everywhere:
  // the one under way is given up, and what an earlier one gave is taken away. A form stays as it is.
  const read = shown.kind !== "form" && shown.kind !== "entering";
  const withheld = useRef(false);
  const withhold = () => {
    if (!read) return;
    withheld.current = true;
    asking.current?.abort();
    flushSync(() => setShown(FIRST));
  };
  useReturn(withhold, () => {
    withhold();
    if (!withheld.current) return;
    withheld.current = false;
    setVisit((now) => now + 1);
  });
  const again = () => pause.current?.abort();

  async function send(request: FoundingRequest) {
    if (flight.current) return;
    const own = (flight.current = new AbortController());
    sent.current = request;
    setErrors(NO_ERRORS);
    setState("sending");
    const answer = await sendFounding(request, own.signal);
    if (own.signal.aborted) return;
    flight.current = undefined;
    if (answer.kind === "unconfirmed") return setState("unconfirmed");
    if (answer.kind === "refused") {
      // The API says which name, and gives both faults one message (ADR-ARCH-040): what was sent tells them apart.
      const wrong = (name: "company" | "workspace", field: "organizationName" | "workspaceName") =>
        answer.fields.includes(field) ? (nameError(name, request[field]) ?? "Ce nom n'est pas accepté. Corrigez-le, puis réessayez.") : undefined;
      sent.current = undefined;
      setState("editing");
      return refuse({ company: wrong("company", "organizationName"), workspace: wrong("workspace", "workspaceName") });
    }
    sent.current = undefined;
    setNames(NO_NAMES);
    setState("editing");
    if (!sameName(answer.name, request.organizationName)) {
      // An opening gives the company's name: this answer may be older than a return to the tab.
      earlier.current = { id: request.organizationId, notFounded: measureName(request.organizationName).trimmed };
      setShown(FIRST);
      return setVisit((now) => now + 1);
    }
    setShown({ kind: "entering" });
    tellFounded();
    router.replace("/");
  }

  /** Says what is wrong with the names. A workspace that takes the company's name has no fault of its own, unless it alone was refused. */
  function refuse({ company, workspace }: NameErrors) {
    const own = names.changing || !company;
    if (workspace && own) setNames((now) => ({ ...now, changing: true }));
    setErrors({ company, workspace: own ? workspace : undefined, focus: company ? "company" : "workspace" });
  }

  function submit() {
    if (shown.kind !== "form") return;
    // The very request that had no answer.
    if (sent.current) return void send(sent.current);
    const { company, workspace = company } = names;
    const wrong = { company: nameError("company", company), workspace: nameError("workspace", workspace) };
    if (wrong.company || wrong.workspace) return refuse(wrong);
    void send({ author: shown.author, organizationId: shown.reference, organizationName: company, workspaceName: workspace });
  }

  /** A fault is told until its own name changes. */
  function edit(next: Names) {
    setNames(next);
    const same = (next.workspace ?? next.company) === (names.workspace ?? names.company);
    setErrors({ company: next.company === names.company ? errors.company : undefined, workspace: next.changing && same ? errors.workspace : undefined });
  }

  return (
    <div data-founding="" className="flex min-h-svh flex-1 flex-col overflow-x-clip bg-muted lg:grid lg:grid-cols-[28.75rem_minmax(0,1fr)] lg:gap-16 lg:pl-12">
      <div className="flex flex-col px-4 lg:px-0">
        <header className="flex h-16 shrink-0 items-center justify-between gap-4 lg:h-24">
          <p data-product="" className="flex items-center gap-2.5 font-heading text-lg leading-none font-semibold">
            <Mark />
            {PRODUCT_NAME}
          </p>
          <div className="-mr-2.5 lg:hidden">{signOut}</div>
        </header>
        <main className="flex flex-1 flex-col gap-5 py-6 text-base lg:justify-center">
          {message}
          {shown.kind === "opening" && <NotOpened {...shown} onAgain={again} />}
          {shown.kind === "ended" && (
            <>
              {sessionEnded}
              <Button variant="outline" size="lg" className="w-full" onClick={again}>
                Réessayer
              </Button>
            </>
          )}
          {shown.kind === "companies" && <Companies companies={shown.companies} />}
          {shown.kind === "form" && <FoundingForm names={names} onNames={edit} errors={errors} state={state} onSubmit={submit} />}
          {shown.kind === "earlier" && <Earlier {...shown} />}
          {shown.kind === "entering" && (
            <div aria-hidden="true" className="flex">
              <StatusBadge status="waiting">{ENTERING}</StatusBadge>
            </div>
          )}
          {/* Announces it to a screen reader, in place of the badge: it is in the page from the start, before its words. */}
          <p role="status" className="sr-only">
            {shown.kind === "entering" && ENTERING}
          </p>
        </main>
        <footer className="hidden h-24 shrink-0 items-center justify-between gap-4 lg:flex">
          {account}
          <div className="-mr-2.5">{signOut}</div>
        </footer>
      </div>
      <SeenProduct company={shown.kind === "form" ? names.company : ""} account={seenAccount} />
    </div>
  );
}

/** While nothing says what the person may found with: no form. */
function NotOpened({ failed, trying, onAgain }: { failed: boolean; trying: boolean; onAgain: () => void }) {
  return (
    <>
      {failed ? <PageTitle step="Entreprise">Cette page n&apos;a pas pu s&apos;ouvrir</PageTitle> : <StatusBadge status="waiting">Lecture en cours</StatusBadge>}
      <StatusMessage live>{failed && "Vérifiez votre connexion. Nous réessayons régulièrement : vous pouvez rester sur cette page."}</StatusMessage>
      {failed && (
        <Button size="lg" className="w-full" aria-busy={trying} onClick={onAgain}>
          <RefreshCw aria-hidden="true" data-icon="inline-start" className={trying ? "animate-spin motion-reduce:animate-none" : undefined} />
          Réessayer
        </Button>
      )}
    </>
  );
}

/** The one entrance of the product, whatever the company: no address opens one of several. */
function Enter({ company }: { company: string }) {
  return (
    <Link href="/" prefetch={false} data-slot="button" className={cn(buttonVariants({ variant: "outline", size: "lg" }), "h-auto min-h-9 w-full justify-between py-2 text-left whitespace-normal")}>
      <span className="min-w-0 wrap-anywhere">
        Ouvrir <ShownText>{company}</ShownText>
      </span>
      <ChevronRight aria-hidden="true" data-icon="inline-end" />
    </Link>
  );
}

/** The companies the account has, each with the way in; `children`, what is to be said of one of them. */
function Companies({ companies, children }: { companies: Company[]; children?: ReactNode }) {
  return (
    <>
      <PageTitle step="Entreprise">{companies.length === 1 ? "Vous avez déjà une entreprise sur Rocelis." : "Vous avez déjà des entreprises sur Rocelis."}</PageTitle>
      {children}
      <ul className="flex flex-col gap-2">
        {companies.map(({ id, name }) => (
          <li key={id}>
            <Enter company={name} />
          </li>
        ))}
      </ul>
    </>
  );
}

function Earlier({ company, notFounded, companies }: { company: string; notFounded: string; companies: Company[] }) {
  return (
    <Companies companies={companies}>
      <StatusMessage>
        Une demande précédente a créé <strong className="wrap-anywhere"><ShownText>{company}</ShownText></strong>.{" "}
        <strong className="wrap-anywhere"><ShownText>{notFounded}</ShownText></strong> n&apos;a pas été créée.
      </StatusMessage>
    </Companies>
  );
}
