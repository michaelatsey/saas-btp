"use client";

import { useRouter } from "next/navigation";
import { useEffect } from "react";

/** Renders the page again on the server by a request of this site's, which carries the session's cookie. */
export function ReadAgain() {
  const router = useRouter();
  useEffect(() => router.refresh(), [router]);
  return null;
}
