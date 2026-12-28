import { CircleCheck, LoaderCircle, UserRound } from "lucide-react";

const BADGES = {
  success: { Icon: CircleCheck, look: "border-success bg-success-subtle text-success" },
  neutral: { Icon: UserRound, look: "border-border bg-muted text-foreground" },
  waiting: { Icon: LoaderCircle, look: "border-border bg-muted text-foreground" },
};

/** A status told in a word or two, with its icon and its colour (design/field-interface-rules.md, rule 5). */
export function StatusBadge({ status, children }: { status: keyof typeof BADGES; children: string }) {
  const { Icon, look } = BADGES[status];
  const waiting = status === "waiting";
  return (
    <p className={`inline-flex w-fit items-center gap-2 rounded-lg border px-3 py-2 text-base font-semibold whitespace-nowrap ${look}`}>
      <Icon aria-hidden="true" data-status-icon={waiting ? undefined : ""} className={waiting ? "size-6 animate-spin motion-reduce:animate-none" : "size-6"} />
      {children}
    </p>
  );
}
