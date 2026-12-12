import { connection } from "next/server";

import { readiness } from "@/server/health";

// What the container image's health check requests (healthcheck.mjs, ADR-ARCH-068). `node:sqlite` is
// synchronous: without `connection()`, Cache Components would run it once, at build time, and serve
// that answer for good (Next.js docs, connection, "Synchronous database drivers").
export async function GET(): Promise<Response> {
  await connection();
  return readiness();
}
