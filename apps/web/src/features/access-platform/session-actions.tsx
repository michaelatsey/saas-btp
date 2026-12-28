"use client";

import { ChevronDown, LoaderCircle, LogOut, MonitorX, UserRound } from "lucide-react";
import { useRouter } from "next/navigation";
import { type ReactNode, useState, useTransition } from "react";

import { PageHeader } from "@/components/page-layout";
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

type Action = "sign-out" | "end-others";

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

/** What to tell the person, and whether the page must be read again: their session may be over. */
async function act(action: Action): Promise<{ message?: Message; readAgain?: boolean }> {
  if (!navigator.onLine) return { message: { text: NOT_SENT[action] } };
  const answer = await send(action);
  if (!answer) return { message: { text: NO_ANSWER[action] } };

  if (action === "end-others") {
    if (answer.status === 204) return { message: { text: "Vos autres appareils sont déconnectés.", done: true } };
    // The session is over. The page says so when the BFF knows it; until its next refresh it may not.
    if (answer.status === 401) {
      const text = "Vos autres appareils n'ont pas pu être déconnectés. Reconnectez-vous, puis réessayez.";
      return { message: { text }, readAgain: true };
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

/**
 * The page's header with the person's account: one button, whose menu holds signing out of this device and
 * ending every other session (BP-002 TSK-10). Rendered whatever the state, so that what it says of a
 * sign-out stays, below the header, once the page shows the person signed out.
 */
export function SessionActions({ state }: { state: SignInState }) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [connected, setConnected] = useState(false);
  const [message, setMessage] = useState<Message>();

  function run(action: Action) {
    if (pending) return;
    setMessage(undefined);
    startTransition(async () => {
      const { message: told, readAgain } = await act(action);
      // Shown at once, whatever becomes of the page read again: the connection may drop in between.
      setMessage(told);
      // After an await, React needs a transition of its own to follow the page read again.
      if (readAgain) startTransition(() => router.refresh());
    });
  }

  const actions = offered(state);
  const account = actions.length > 0 && (
    <DropdownMenu onOpenChange={(open) => open && setConnected(state === "signed-in" && !document.querySelector(ENDED))}>
      <DropdownMenuTrigger render={<Button variant="outline" size="lg" aria-busy={pending} />}>
        {pending ? <LoaderCircle aria-hidden="true" className="animate-spin motion-reduce:animate-none" /> : <UserRound aria-hidden="true" />}
        Votre compte
        <ChevronDown aria-hidden="true" />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end">
        <DropdownMenuGroup>
          {connected && (
            // The page may learn it while the menu is open.
            <DropdownMenuLabel className={WHILE_NOT_ENDED}>
              <StatusBadge status="success">Connecté</StatusBadge>
            </DropdownMenuLabel>
          )}
          {actions.map((action) => {
            const { Icon, label } = ITEMS[action];
            return (
              <DropdownMenuItem key={action} onClick={() => run(action)}>
                <Icon aria-hidden="true" />
                {label}
              </DropdownMenuItem>
            );
          })}
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  );

  return (
    <PageHeader
      account={account}
      message={
        <StatusMessage live status={message?.done ? "success" : "warning"}>
          {message?.text}
        </StatusMessage>
      }
    />
  );
}
