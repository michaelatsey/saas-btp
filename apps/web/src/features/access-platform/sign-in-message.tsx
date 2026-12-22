import { TriangleAlert } from "lucide-react";

/** What stands in the way of signing in, and what to do: colour, icon and words together (rule 5). */
export function SignInMessage({ children }: { children: string }) {
  return (
    <p className="flex items-start gap-2 rounded-lg bg-warning px-3 py-2 text-base font-semibold text-warning-foreground">
      <TriangleAlert aria-hidden="true" data-status-icon="" className="size-6 shrink-0" />
      <span>{children}</span>
    </p>
  );
}
