"use client";

import { LoaderCircle, LogIn } from "lucide-react";
import { useEffect, useRef, useState, useTransition } from "react";

import { Button } from "@/components/ui/button";

import { SignInMessage } from "./sign-in-message";

// BP-002 contract.md §7, "No connection", word for word (BP002-R16, BP002-AC-07).
const NO_CONNECTION = "La connexion à votre compte demande du réseau. Réessayez une fois connecté.";
const NOT_STARTED = "La connexion n'a pas pu commencer. Réessayez dans un instant.";

/** Past it, the request is given up: a late answer must not open the sign-in pages. */
const ANSWER_LIMIT_MS = 10_000;

/** The URL of the identity host's sign-in pages, or what to tell the person. */
async function askToSignIn(): Promise<{ url: string } | { message: string }> {
  if (!navigator.onLine) return { message: NO_CONNECTION };
  const limit = new AbortController();
  const timer = setTimeout(() => limit.abort(), ANSWER_LIMIT_MS);
  try {
    const response = await fetch("/bff/sign-in", { method: "POST", headers: { "X-CSRF": "1" }, signal: limit.signal });
    if (!response.ok) return { message: NOT_STARTED };
    const { authorizationUrl } = (await response.json()) as { authorizationUrl: string };
    return { url: authorizationUrl };
  } catch {
    // The browser may say it is online with no way to the server.
    return { message: NO_CONNECTION };
  } finally {
    clearTimeout(timer);
  }
}

/**
 * The one way to sign in, on every screen that offers it. It is a button and never a link to a page:
 * without a connection, following a link would leave the application for the browser's error page.
 */
export function SignInButton({ variant = "default" }: { variant?: "default" | "outline" }) {
  const [asking, startTransition] = useTransition();
  // The request is answered and the browser is opening the sign-in pages, which no transition follows.
  const [leaving, setLeaving] = useState(false);
  const pending = asking || leaving;
  // The end of the wait of the last attempt only.
  const waiting = useRef<ReturnType<typeof setTimeout>>(undefined);
  const [message, setMessage] = useState<string>();

  // Back from the sign-in pages, the browser may show this page as it was left, waiting.
  useEffect(() => {
    const shown = (event: PageTransitionEvent) => {
      if (!event.persisted) return;
      clearTimeout(waiting.current);
      setLeaving(false);
    };
    window.addEventListener("pageshow", shown);
    return () => {
      window.removeEventListener("pageshow", shown);
      clearTimeout(waiting.current);
    };
  }, []);

  function signIn() {
    if (pending) return;
    setMessage(undefined);
    startTransition(async () => {
      const answer = await askToSignIn();
      if ("url" in answer) {
        window.location.assign(answer.url);
        // The sign-in pages may never open: stopped by the person, or too slow. The button serves again.
        clearTimeout(waiting.current);
        waiting.current = setTimeout(() => setLeaving(false), ANSWER_LIMIT_MS);
      }
      // After an await, React needs a transition of its own to show this and the end of the wait at once.
      startTransition(() => {
        if ("url" in answer) setLeaving(true);
        else setMessage(answer.message);
      });
    });
  }

  const Icon = pending ? LoaderCircle : LogIn;
  return (
    <div className="flex w-full flex-col gap-3">
      <div role="status" className="empty:hidden">
        {message && <SignInMessage>{message}</SignInMessage>}
      </div>
      <Button variant={variant} className="w-full" aria-busy={pending} onClick={signIn}>
        <Icon aria-hidden="true" data-icon="inline-start" className={pending ? "animate-spin" : undefined} />
        Se connecter
      </Button>
    </div>
  );
}
