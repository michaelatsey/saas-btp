"use client";

import { usePathname } from "next/navigation";
import { useEffect, useState, useSyncExternalStore } from "react";

import { StatusMessage } from "@/components/status-message";

// The address of the company that has just been founded, from the founding page to that company's own, in the memory of
// the open document: a reload does not say it again. No name is in it.
let founded: string | undefined;
let forgetting: ReturnType<typeof setTimeout>;
const listeners = new Set<() => void>();

function set(value: string | undefined) {
  founded = value;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

/** To be said at `address`, that of the company that the founder now enters. */
export const tellFounded = (address: string) => set(address);

/** After the element that announces the sentence is there, for a screen reader to see it come. */
const ANNOUNCED_AFTER_MS = 100;

/** Says it once: until the person leaves the company's first page. */
export function FoundedMessage() {
  const path = usePathname();
  const shown = useSyncExternalStore(subscribe, () => founded, () => undefined) === path;
  const [announcing, setAnnouncing] = useState(false);
  useEffect(() => {
    const timer = setTimeout(() => setAnnouncing(true), ANNOUNCED_AFTER_MS);
    return () => clearTimeout(timer);
  }, []);
  useEffect(() => {
    if (!shown) return;
    clearTimeout(forgetting);
    // Not at once: React may undo an effect and make it again on the same page.
    return () => void (forgetting = setTimeout(() => set(undefined)));
  }, [shown]);
  return (
    <StatusMessage status="success" live>
      {shown && announcing && "Votre entreprise est créée sur Rocelis."}
    </StatusMessage>
  );
}
