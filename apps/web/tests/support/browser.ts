import { NextRequest } from "next/server";

import { GET as callback } from "../../src/app/bff/sign-in/callback/route";
import { GET as complete } from "../../src/app/bff/sign-in/complete/route";
import { POST as start } from "../../src/app/bff/sign-in/route";
import { type Connection, fromConnection } from "./connection";
import { type fakeHost, parseSetCookie, WEB } from "./sign-in";

type Handler = (request: NextRequest) => Promise<Response>;

/** A person's browser, its requests arriving through `connection`, before the BFF's Route Handlers: it sends the cookies it holds, and keeps or drops those it is given. */
export function createBrowser(host: ReturnType<typeof fakeHost>, connection: Connection = {}) {
  const cookies = new Map<string, string>();

  async function visit(handler: Handler, path: string, init: { method?: string; headers?: Record<string, string> } = {}): Promise<Response> {
    const cookie = [...cookies].map(([name, value]) => `${name}=${value}`).join("; ");
    const response = await fromConnection(connection, () =>
      handler(new NextRequest(new URL(path, WEB), { ...init, headers: { ...(cookie && { cookie }), ...init.headers } })),
    );
    for (const line of response.headers.getSetCookie()) {
      const { name, value, attributes } = parseSetCookie(line);
      if (attributes.get("max-age") === "0") cookies.delete(name);
      else cookies.set(name, value);
    }
    return response;
  }

  /** The whole sign-in, the identity host's pages included. */
  async function signIn(): Promise<void> {
    const asked = await visit(start, "/bff/sign-in", { method: "POST", headers: { "X-CSRF": "1" } });
    const { authorizationUrl } = (await asked.json()) as { authorizationUrl: string };
    const { headers } = await host.handle({ method: "GET", url: authorizationUrl, headers: new Headers(), body: "" });
    await visit(callback, headers.location);
    await visit(complete, "/bff/sign-in/complete");
  }

  return { cookies, connection, visit, signIn };
}
