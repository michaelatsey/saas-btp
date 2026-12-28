import { ArrowRight, LoaderCircle } from "lucide-react";

/** What a page's main action ends with: an arrow, or the wait for what it asked. */
export function ActionArrow({ busy = false }: { busy?: boolean }) {
  const Icon = busy ? LoaderCircle : ArrowRight;
  return <Icon aria-hidden="true" data-icon="inline-end" className={busy ? "animate-spin motion-reduce:animate-none" : undefined} />;
}
