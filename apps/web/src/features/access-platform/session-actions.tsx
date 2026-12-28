"use client";

import { ChevronDown, LoaderCircle, LogOut, MonitorX, UserRound } from "lucide-react";
import { usePathname } from "next/navigation";
import { type ReactNode, use, useLayoutEffect, useState, useTransition } from "react";

import { useReadAgain } from "@/components/fresh-names";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import type { SignInState } from "@/server/data/access-platform";

import { NO_CONNECTION } from "./no-connection";

export type Action = "sign-out" | "end-others";

type Message = { text: ReactNode; done?: boolean };

/** Past it, the request is given up: above the time the BFF gives the identity host. */
const ANSWER_LIMIT_MS = 20_000;

const REQUESTS: Record<Action, [path: string, method: string]> = {
  "sign-out": ["/bff/sign-out", "POST"],
  "end-others": ["/bff/identity/me/sessions/others", "DELETE"],
};

/** A page that says the session is over, which only the API may know: the header then never says « Connecté ». */
const ENDED = "[data-session-ended]";

/** What holds only while the page does not say that the session is over, which it may learn at any moment. */
const WHILE_NOT_ENDED = "[body:has([data-session-ended])_&]:hidden";

// Without a connection nothing is sent, so nothing has ended; a request without an answer may have
// been served.
const NOT_SENT: Record<Action, ReactNode> = {
  "sign-out": <>{NO_CONNECTION}<span className={WHILE_NOT_ENDED}> Vous êtes toujours connecté sur cet appareil.</span></>,
  "end-others": `${NO_CONNECTION} Vos autres appareils restent connectés.`,
};
const NO_ANSWER: Record<Action, ReactNode> = {
  "sign-out": <>{NO_CONNECTION}<span className={WHILE_NOT_ENDED}> Vous êtes peut-être encore connecté sur cet appareil.</span></>,
  "end-others": `${NO_CONNECTION} Vos autres appareils sont peut-être encore connectés.`,
};

/** The BFF's answer, its body included, or undefined without one. */
async function send(action: Action): Promise<{ status: number; body: string } | undefined> {
  const [path, method] = REQUESTS[action];
  const limit = new AbortController();
  const timer = setTimeout(() => limit.abort(), ANSWER_LIMIT_MS);
  try {
    const response = await fetch(path, { method, headers: { "X-CSRF": "1" }, signal: limit.signal });
    return { status: response.status, body: await response.text() };
  } catch {
    return undefined;
  } finally {
    clearTimeout(timer);
  }
}

/** What the identity host said of the session, by the answer of `POST /bff/sign-out`; undefined for any other answer. */
function identityHostOutcome(body: string): string | undefined {
  try {
    return (JSON.parse(body) as { identityHost?: string } | null)?.identityHost;
  } catch {
    return undefined;
  }
}

/**
 * What to tell the person, and whether the page must be read again: their session may be over. `mayBeIn`: it may
 * not be either, so signing out must be possible even when that read does not come.
 */
type Outcome = { message?: Message; readAgain?: boolean; mayBeIn?: boolean };

async function act(action: Action): Promise<Outcome> {
  if (!navigator.onLine) return { message: { text: NOT_SENT[action] } };
  const answer = await send(action);
  if (!answer) return { message: { text: NO_ANSWER[action] } };

  if (action === "end-others") {
    if (answer.status === 204) return { message: { text: "Vos autres appareils sont déconnectés.", done: true } };
    // The session is over. The page says so when the BFF knows it; until its next refresh it may not.
    if (answer.status === 401) {
      const text = "Vos autres appareils n'ont pas pu être déconnectés. Reconnectez-vous, puis réessayez.";
      return { message: { text }, readAgain: true, mayBeIn: true };
    }
    return { message: { text: "Vos autres appareils n'ont pas pu être déconnectés. Réessayez dans un instant." } };
  }

  const identityHost = identityHostOutcome(answer.body);
  if (identityHost !== undefined && answer.status === 503) {
    const text = "Vous êtes déconnecté de ce navigateur, mais votre session n'a pas pu être fermée. Reconnectez-vous, puis déconnectez vos autres appareils.";
    return { message: { text }, readAgain: true };
  }
  if (identityHost === undefined || answer.status !== 200) {
    const text = <>La déconnexion n&apos;a pas pu se faire.<span className={WHILE_NOT_ENDED}> Vous êtes peut-être encore connecté.</span> Réessayez dans un instant.</>;
    return { message: { text } };
  }
  if (identityHost === "unconfirmed") {
    const text =
      "Vous êtes déconnecté sur cet appareil, mais le service n'a pas pu le confirmer. Pour plus de sûreté, reconnectez-vous plus tard et déconnectez vos autres appareils.";
    return { message: { text }, readAgain: true };
  }
  return { readAgain: true };
}

/** What each state offers. Signing out also when the sessions cannot be read: the browser still names one, which the next person could find. */
export function offered(state: SignInState): Action[] {
  if (state === "signed-in") return ["sign-out", "end-others"];
  return state === "unavailable" ? ["sign-out"] : [];
}

const ITEMS: Record<Action, { Icon: typeof LogOut; label: string }> = {
  "sign-out": { Icon: LogOut, label: "Se déconnecter" },
  "end-others": { Icon: MonitorX, label: "Déconnecter mes autres appareils" },
};

export type SessionActions = { pending: boolean; message: ReactNode; run: (action: Action) => void };

/**
 * Signing out of this device and ending every other session (BP-002 TSK-10), and what they answered. Held
 * above every state of the account, so that what is said of a sign-out stays once the person is signed out. An
 * answer that changes nothing of the session is about the page where it was asked: it leaves with that page.
 */
export function useSessionActions(): SessionActions {
  const { reading, unreachable, readAgain } = useReadAgain();
  const path = usePathname();
  // The transition lasts as long as `use` waits for the answer. An async one would hold back every other
  // transition of the page, a click on the menu included, until the answer comes.
  const [asking, startTransition] = useTransition();
  const [request, setRequest] = useState<Promise<Outcome>>();
  const outcome = request && use(request);

  // The session may be over: the names leave at once, whatever becomes of the page read again.
  useLayoutEffect(() => {
    if (outcome?.readAgain) queueMicrotask(readAgain);
  }, [outcome, readAgain]);

  const [at, setAt] = useState(path);
  if (at !== path) {
    setAt(path);
    if (outcome && !outcome.readAgain) setRequest(undefined);
  }

  // The read that this outcome asked for, and none of those that follow it.
  const [own, setOwn] = useState<{ outcome?: Outcome; step: "asked" | "begun" | "over" }>({ step: "asked" });
  if (own.outcome !== outcome) setOwn({ outcome, step: "asked" });
  else if (own.step === "asked" && reading) setOwn({ outcome, step: "begun" });
  else if (own.step === "begun" && !reading) setOwn({ outcome, step: "over" });

  const awaited = !!outcome?.readAgain && own.step !== "over" && reading && !(outcome.mayBeIn && unreachable);
  const pending = asking || awaited;
  function run(action: Action) {
    if (pending) return;
    setRequest(undefined);
    startTransition(() => setRequest(act(action)));
  }
  const told = outcome?.message;
  const message = (
    <StatusMessage live status={told?.done ? "success" : "warning"}>
      {told?.text}
    </StatusMessage>
  );
  return { pending, message, run };
}

/** The account's icon, or the wait for what it was asked. */
export function AccountIcon({ pending, Icon = UserRound }: { pending: boolean; Icon?: typeof UserRound }) {
  return pending ? <LoaderCircle aria-hidden="true" className="animate-spin motion-reduce:animate-none" /> : <Icon aria-hidden="true" />;
}

export function SessionItems({ offers, run, className }: { offers: Action[]; run: SessionActions["run"]; className?: string }) {
  return offers.map((action) => {
    const { Icon, label } = ITEMS[action];
    return (
      <DropdownMenuItem key={action} className={className} onClick={() => run(action)}>
        <Icon aria-hidden="true" />
        {label}
      </DropdownMenuItem>
    );
  });
}

// The sizes of the pages without the product's menu (design/field-interface-rules.md, rules 1, 2 and 4).
const PLAIN = {
  menu: "w-fit min-w-(--anchor-width) flex flex-col gap-1 border border-input ring-0 touch:gap-2 motion-reduce:animate-none",
  group: "flex flex-col gap-1 touch:gap-2",
  item: "min-h-9 gap-2 px-2 focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset touch:min-h-12",
};

/** The account's one button in the header of a page without the product's menu. */
export function SessionMenu({ state, actions: { pending, run } }: { state: SignInState; actions: SessionActions }) {
  const [connected, setConnected] = useState(false);
  if (offered(state).length === 0) return null;
  return (
    <DropdownMenu onOpenChange={(open) => open && setConnected(state === "signed-in" && !document.querySelector(ENDED))}>
      <DropdownMenuTrigger render={<Button variant="outline" size="lg" aria-busy={pending} />}>
        <AccountIcon pending={pending} />
        Votre compte
        <ChevronDown aria-hidden="true" />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className={PLAIN.menu}>
        <DropdownMenuGroup className={PLAIN.group}>
          {connected && (
            // The page may learn it while the menu is open.
            <DropdownMenuLabel className={WHILE_NOT_ENDED}>
              <StatusBadge status="success">Connecté</StatusBadge>
            </DropdownMenuLabel>
          )}
          <SessionItems offers={offered(state)} run={run} className={PLAIN.item} />
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
