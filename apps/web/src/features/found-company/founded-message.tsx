"use client";

import { usePathname } from "next/navigation";
import { useEffect, useState, useSyncExternalStore } from "react";

import { StatusMessage } from "@/components/status-message";

// That a company has just been founded, from the founding page to the first page, in the memory of the open
// document: a reload does not say it again. No name is in it.
let founded = false;
let forgetting: ReturnType<typeof setTimeout>;
const listeners = new Set<() => void>();

function set(value: boolean) {
  founded = value;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

/** To be said on the first page that the founder now enters. */
export const tellFounded = () => set(true);

/** After the element that announces the sentence is there, for a screen reader to see it come. */
const ANNOUNCED_AFTER_MS = 100;

/** Says it once: until the person leaves the first page. */
export function FoundedMessage() {
  const path = usePathname();
  const shown = useSyncExternalStore(subscribe, () => founded, () => false) && path === "/";
  const [announcing, setAnnouncing] = useState(false);
  useEffect(() => {
    const timer = setTimeout(() => setAnnouncing(true), ANNOUNCED_AFTER_MS);
    return () => clearTimeout(timer);
  }, []);
  useEffect(() => {
    if (!shown) return;
    clearTimeout(forgetting);
    // Not at once: React may undo an effect and make it again on the same page.
    return () => void (forgetting = setTimeout(() => set(false)));
  }, [shown]);
  return (
    <StatusMessage status="success" live>
      {shown && announcing && "Votre entreprise est créée sur Rocelis."}
    </StatusMessage>
  );
}
