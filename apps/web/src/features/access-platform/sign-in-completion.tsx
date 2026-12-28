import { ActionArrow } from "@/components/action-arrow";
import { buttonVariants } from "@/components/ui/button";

const COMPLETE = "/bff/sign-in/complete";

/**
 * Goes to the sign-in's last step by itself, without a script, so that the session cookie is set by a
 * navigation of this site (ADR-ARCH-059 decision 6). The link is for a browser that does not: a plain
 * anchor, since next/link could ask for its target ahead of time, and the step serves once.
 */
export function SignInCompletion() {
  return (
    <>
      <meta httpEquiv="refresh" content={`0;url=${COMPLETE}`} />
      <p>Encore un instant.</p>
      <a href={COMPLETE} className={buttonVariants({ size: "lg", className: "w-full" })}>
        Continuer
        <ActionArrow />
      </a>
    </>
  );
}
