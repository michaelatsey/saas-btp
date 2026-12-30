"use client";

import { LogOut, UserRound } from "lucide-react";
import { createContext, type ReactNode, useContext, useState } from "react";

import { shownMenu } from "@/components/menu-entries";
import { PageColumns, PageFrame, PageHeader } from "@/components/page-layout";
import { StatusBadge } from "@/components/status-badge";
import { Button } from "@/components/ui/button";
import { STATEMENT } from "@/lib/product";
import type { SignInState } from "@/server/data/access-platform";

import { AccountMenu } from "./account-menu";
import { type SessionActions, SessionMenu, useSessionActions } from "./session-actions";

const SessionContext = createContext<{ message: ReactNode; signOut: () => void } | undefined>(undefined);

function useSession() {
  const session = useContext(SessionContext);
  if (!session) throw new Error("FoundingSession is missing above");
  return session;
}

/**
 * The account around the founding page. It holds the account's actions above every state, so that what a sign-out
 * answered is still said once the person is signed out. Nothing of `children` outlives a sign-out that was sent, whatever
 * its answer, none included: they are taken out of the page at once, and what was typed there with them (BP001-R6).
 */
export function FoundingSession({ state, otherwise, children }: { state: SignInState; otherwise: ReactNode; children: ReactNode }) {
  const actions = useSessionActions();
  const { pending, message, run } = actions;
  const [sent, setSent] = useState(false);

  function signOut() {
    if (pending) return;
    // Without a connection nothing is sent (./session-actions.tsx): the person is still there, and so is what they typed.
    setSent(navigator.onLine);
    run("sign-out");
  }

  if (state === "signed-in" && !(sent && pending)) {
    return (
      <div data-sign-in-state={state} className="contents">
        <SessionContext value={{ message, signOut }}>{children}</SessionContext>
      </div>
    );
  }
  const leaving = state === "signed-in";
  return (
    <div data-sign-in-state={state} className="contents">
      <PageFrame>
        <PageHeader account={!leaving && <SessionMenu state={state} actions={actions} />} message={message} />
        <PageColumns inProduct={leaving} sentence={state === "unavailable" ? STATEMENT.company : STATEMENT.invitation}>
          {leaving ? <StatusBadge status="waiting">Déconnexion en cours</StatusBadge> : otherwise}
        </PageColumns>
      </PageFrame>
    </div>
  );
}

export function SignOutButton() {
  const { signOut } = useSession();
  return (
    <Button variant="ghost" onClick={signOut}>
      <LogOut aria-hidden="true" data-icon="inline-start" />
      Se déconnecter
    </Button>
  );
}

/** What a sign-out answered, when the person is still there to read it. */
export function SessionMessage() {
  return useSession().message;
}

/** The account the person is signed in with. The product holds no name of a person: the words of its menu stand for it. */
export function AccountLine() {
  return (
    <p className="flex items-center gap-2 text-sm font-medium">
      <UserRound aria-hidden="true" className="size-4" />
      Votre compte
    </p>
  );
}

const IDLE: SessionActions = { pending: false, message: null, run: () => {} };

/** The account's place in the product's menu, where that menu is seen and not used. */
export function SeenAccount() {
  return <AccountMenu path="/" entries={shownMenu().account} actions={IDLE} />;
}
