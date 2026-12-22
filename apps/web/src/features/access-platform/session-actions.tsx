"use client";

import { CircleCheck, LoaderCircle, LogOut, MonitorX } from "lucide-react";
import { useRouter } from "next/navigation";
import { useState, useTransition } from "react";

import { Button } from "@/components/ui/button";

import { NO_CONNECTION } from "./no-connection";
import { SignInMessage } from "./sign-in-message";

type Action = "sign-out" | "end-others";

type Message = { text: string; done?: boolean };

/** Past it, the request is given up: above the time the BFF gives the identity host. */
const ANSWER_LIMIT_MS = 20_000;

const REQUESTS: Record<Action, [path: string, method: string]> = {
  "sign-out": ["/bff/sign-out", "POST"],
  "end-others": ["/bff/identity/me/sessions/others", "DELETE"],
};

// Without a connection nothing is sent, so nothing has ended; a request without an answer may have
// been served.
const NOT_SENT: Record<Action, string> = {
  "sign-out": `${NO_CONNECTION} Vous êtes toujours connecté sur cet appareil.`,
  "end-others": `${NO_CONNECTION} Vos autres appareils restent connectés.`,
};
const NO_ANSWER: Record<Action, string> = {
  "sign-out": `${NO_CONNECTION} Vous êtes peut-être encore connecté sur cet appareil.`,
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
    return { message: { text: "La déconnexion n'a pas pu se faire. Vous êtes peut-être encore connecté. Réessayez dans un instant." } };
  }
  if (identityHost === "unconfirmed") {
    const text =
      "Vous êtes déconnecté sur cet appareil, mais le service n'a pas pu le confirmer. Pour plus de sûreté, reconnectez-vous plus tard et déconnectez vos autres appareils.";
    return { message: { text }, readAgain: true };
  }
  return { readAgain: true };
}

/**
 * Signing out of this device and ending every other session (BP-002 TSK-10). Rendered whatever the
 * state, so that what it says of a sign-out stays once the page shows the person signed out.
 */
export function SessionActions({ state }: { state: string }) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [asked, setAsked] = useState<Action>();
  const [message, setMessage] = useState<Message>();

  function run(action: Action) {
    if (pending) return;
    setAsked(action);
    setMessage(undefined);
    startTransition(async () => {
      const { message: told, readAgain } = await act(action);
      // Shown at once, whatever becomes of the page read again: the connection may drop in between.
      setMessage(told);
      // After an await, React needs a transition of its own to follow the page read again.
      if (readAgain) startTransition(() => router.refresh());
    });
  }

  const button = (action: Action, Icon: typeof LogOut, label: string) => {
    const busy = pending && asked === action;
    const Shown = busy ? LoaderCircle : Icon;
    return (
      <Button variant="outline" className="w-full" aria-busy={busy} onClick={() => run(action)}>
        <Shown aria-hidden="true" data-icon="inline-start" className={busy ? "animate-spin" : undefined} />
        {label}
      </Button>
    );
  };

  return (
    <>
      <div role="status" className="empty:hidden">
        {message && !message.done && <SignInMessage>{message.text}</SignInMessage>}
        {message?.done && (
          <p className="flex items-start gap-2 rounded-lg bg-success px-3 py-2 text-base font-semibold text-success-foreground">
            <CircleCheck aria-hidden="true" data-status-icon="" className="size-6 shrink-0" />
            <span>{message.text}</span>
          </p>
        )}
      </div>
      {/* Also when the sessions cannot be read: the browser still names one, which the next person could find. */}
      {(state === "signed-in" || state === "unavailable") && button("sign-out", LogOut, "Se déconnecter")}
      {state === "signed-in" && button("end-others", MonitorX, "Déconnecter mes autres appareils")}
    </>
  );
}
