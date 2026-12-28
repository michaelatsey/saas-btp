import { CircleCheck, TriangleAlert } from "lucide-react";
import type { ReactNode } from "react";

const STATUSES = {
  warning: { Icon: TriangleAlert, word: "Attention", box: "border-warning bg-warning-subtle", told: "text-warning" },
  // The word is in the sentence, beside the icon.
  success: { Icon: CircleCheck, word: undefined, box: "border-success bg-success-subtle", told: "text-success" },
};

/**
 * What a person must know, in a sentence, with its icon, its colour and its word (rule 5 of
 * design/field-interface-rules.md), drawn as on the identity host's pages. Without a sentence nothing is
 * shown. `live` announces the sentence when it appears: the element that does is there before it, for a
 * screen reader only.
 */
export function StatusMessage({ status = "warning", word, live, children }: { status?: keyof typeof STATUSES; word?: string; live?: boolean; children?: ReactNode }) {
  const { Icon, box, told, ...usual } = STATUSES[status];
  const shown = word ?? usual.word;
  if (!children && !live) return null;
  return (
    <div
      data-status-message={children ? status : undefined}
      className={children ? `grid ${shown ? "grid-cols-1" : "grid-cols-[auto_minmax(0,1fr)]"} w-full items-start gap-2 rounded-lg border p-4 text-base ${box}` : "sr-only"}
    >
      {children && (
        <p className={`flex items-center gap-2 font-semibold ${told}`}>
          <Icon aria-hidden="true" data-status-icon="" className="size-6 shrink-0" />
          {shown}
        </p>
      )}
      <p role={live ? "status" : undefined}>{children}</p>
    </div>
  );
}
