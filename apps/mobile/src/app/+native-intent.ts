import { readRuntimeConfig } from "@/config/runtime-config";
import { isSignInReturn } from "@/session/sign-in-return";

/**
 * Rewrites the links Android gives before the router reads them
 * (https://docs.expo.dev/router/advanced/native-intent/). The sign-in's return opens the sign-in
 * screen, without its code nor its state, which no route sees: the session reads them from the platform
 * itself (src/session/session.ts). It must not throw.
 */
export function redirectSystemPath({ path }: { path: string; initial: boolean }): string {
  try {
    return isSignInReturn(path, readRuntimeConfig().signInReturnUrl) ? "/sign-in" : path;
  } catch {
    // Without a valid configuration the layout shows its error, whatever the path.
    return "/";
  }
}
