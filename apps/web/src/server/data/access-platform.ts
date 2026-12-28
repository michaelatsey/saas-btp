import "server-only";

import { cookies, headers } from "next/headers";
import { connection } from "next/server";

import { PAGE_READ_HEADER, pageReadNumber } from "@/lib/page-read";

import { sessionStore } from "../session";
import { SESSION_COOKIE } from "../session/cookie";

/**
 * Whether the person is signed in to the web application. `ended`: the browser names a session that
 * is over, so the person was signed in and signs in again. `unavailable`: the sessions cannot be read.
 * `unknown`: the person comes from another site, a navigation from which the browser leaves the
 * session's `SameSite=Strict` cookie out; a request of this site's tells.
 */
export type SignInState = "signed-in" | "ended" | "signed-out" | "unavailable" | "unknown";

/** The number of the read that asked for the page, which proves nothing of anyone. */
export async function readPageNumber(): Promise<number> {
  return pageReadNumber((await headers()).get(PAGE_READ_HEADER));
}

/** Reads the session the request's cookie names; returns nothing else of it. */
export async function readSignInState(): Promise<SignInState> {
  const id = (await cookies()).get(SESSION_COOKIE)?.value;
  if (!id) return (await headers()).get("sec-fetch-site") === "cross-site" ? "unknown" : "signed-out";
  // The store reads the clock, which Cache Components accept at request time only.
  await connection();
  try {
    return sessionStore().read(id) ? "signed-in" : "ended";
  } catch (error) {
    console.error(`Session not read: ${error instanceof Error ? error.message : "failed"}`);
    return "unavailable";
  }
}
