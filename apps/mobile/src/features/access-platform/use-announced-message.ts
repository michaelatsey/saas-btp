import { useEffect, useState } from "react";

import type { SignInState } from "@/session/session";

import { SIGN_IN_MESSAGES } from "./sign-in-messages";

/** How long a region is on the screen before its message: time for Android to attach its view. A margin, not a measure. */
const ATTACH_MS = 500;

// Never the same number twice in one process, the screen left and opened again included.
let attempts = 0;
const nextAttempt = () => ++attempts;

/**
 * The attempt's number in two kinds of space, which nobody sees nor hears. TalkBack drops a live region's
 * text equal to one it is speaking, has queued or spoke within the second, whatever the view
 * (SpeechControllerImpl.hasItemOnQueueOrSpeaking): the same problem twice must not be the same text. Both
 * spaces, U+0020 and U+2002, can end a line, so they move no word.
 */
const mark = (attempt: number) => attempt.toString(2).replaceAll("0", " ").replaceAll("1", "\u2002");

/**
 * The message of a sign-in's problem, given so that the screen reader says it once. A live region is read
 * out when something is added to it, not when it appears with its text. So each attempt has a region of its
 * own (`region`, its key: TalkBack also limits how often it speaks a same view), empty at first. A problem
 * that comes too soon waits for it (`waiting`): no attempt is to start before its message is given.
 */
export function useAnnouncedMessage(state: SignInState, returns: number): { region: number; message?: string; waiting: boolean } {
  const [drawn, setDrawn] = useState(() => ({ state, returns, attempt: nextAttempt() }));
  if (drawn.state !== state || drawn.returns !== returns) {
    // A return can end on a problem before its "busy" was drawn: the count tells it from the one before.
    const begins = drawn.state !== "busy" && (state === "busy" || drawn.returns !== returns);
    setDrawn({ state, returns, attempt: begins ? nextAttempt() : drawn.attempt });
  }
  const { attempt } = drawn;

  const [attached, setAttached] = useState<number>();
  useEffect(() => {
    const timer = setTimeout(() => setAttached(attempt), ATTACH_MS);
    return () => clearTimeout(timer);
  }, [attempt]);

  if (state === "idle" || state === "busy") return { region: attempt, waiting: false };
  if (attached !== attempt) return { region: attempt, waiting: true };
  return { region: attempt, message: SIGN_IN_MESSAGES[state] + mark(attempt), waiting: false };
}
