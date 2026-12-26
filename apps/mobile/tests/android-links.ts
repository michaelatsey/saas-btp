import { act } from "@testing-library/react-native";
import { Linking } from "react-native";

// How Android and React Native 0.88.1 give the application a link, read in their sources:
// - the activity holds the intent that created it. A later one is given to its `onNewIntent`, and
//   replaces the first only if the activity calls `setIntent` (Activity.onNewIntent's documentation);
// - `Linking.getInitialURL` reads the activity's own intent (IntentModule.getInitialURL);
// - the `url` event is sent for a new intent only when the React context exists, else the link is
//   dropped (ReactHostImpl.onNewIntent). It is a task for the JavaScript thread, so it can run after
//   code that was already waiting there.
// React Native also reads the data of NFC intents: this application declares none.

export type Intent = { action: string; data: string | null };
const VIEW = "android.intent.action.VIEW";
export const LAUNCHER: Intent = { action: "android.intent.action.MAIN", data: null };
export const link = (url: string): Intent => ({ action: VIEW, data: url });

const isLink = ({ action, data }: Intent) => action === VIEW && data !== null;

/** The conditions the generated activity may put on `setIntent`: any other has to be read here first. */
const CONDITIONS: Record<string, (intent: Intent) => boolean> = {
  "intent.action == android.content.Intent.ACTION_VIEW": ({ action }) => action === VIEW,
  "intent.data != null": ({ data }) => data !== null,
};

/** Whether this `MainActivity` keeps a new intent as its own, by its Kotlin source. */
function keeps(activity: string, intent: Intent): boolean {
  if (!activity.includes("setIntent(")) return false;
  const condition = activity.match(/override fun onNewIntent\(intent: [\w.]+\) \{\s+if \((.+)\) setIntent\(intent\)\s+super\.onNewIntent\(intent\)\s+\}/)?.[1];
  if (!condition) throw new Error("tests/android-links.ts cannot read this activity's onNewIntent.");
  return condition.split(" && ").every((part) => {
    if (!CONDITIONS[part]) throw new Error(`tests/android-links.ts does not know the condition "${part}".`);
    return CONDITIONS[part](intent);
  });
}

/** One process of the application, created by `intent`. It replaces the links of React Native's Linking. */
export function startProcess(activity: string, intent: Intent) {
  let own = intent;
  let contextReady = false;
  let held: string[] | undefined;
  let answerAfterMs = 0;
  const listeners = new Set<(event: { url: string }) => void>();
  const emit = (url: string) => listeners.forEach((listener) => listener({ url }));

  jest.spyOn(Linking, "getInitialURL").mockImplementation(() => {
    const url = isLink(own) ? own.data : null;
    return new Promise((resolve) => setTimeout(() => resolve(url), answerAfterMs));
  });
  jest.spyOn(Linking, "addEventListener").mockImplementation((_, listener) => {
    listeners.add(listener);
    return { remove: () => listeners.delete(listener) } as unknown as ReturnType<typeof Linking.addEventListener>;
  });

  return {
    /** The React context exists from now on: its JavaScript may not have run yet. */
    reactReady: () => void (contextReady = true),
    /** `getInitialURL` answers after this time; the router stops waiting for it after 150 ms. */
    answerAfter: (ms: number) => void (answerAfterMs = ms),
    /** Keeps the `url` events waiting for the JavaScript thread, until `release`. */
    hold: () => void (held ??= []),
    release: () =>
      act(async () => {
        const waiting = held ?? [];
        held = undefined;
        waiting.forEach(emit);
      }),
    /** Android gives the running activity a new intent. */
    newIntent: (next: Intent) =>
      act(async () => {
        if (keeps(activity, next)) own = next;
        if (!contextReady || !isLink(next)) return;
        if (held) held.push(next.data!);
        else emit(next.data!);
      }),
  };
}
