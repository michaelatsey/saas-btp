// Runs once when a Next.js server starts, before it serves a request (Next.js docs,
// instrumentation). A server missing its configuration logs the variable at start and then answers
// every request with a 500: it never serves a page with a missing or malformed base URL.
export async function register() {
  if (process.env.NEXT_RUNTIME === "nodejs") {
    const { readServerConfig } = await import("./server/config");
    readServerConfig();
  }
}
