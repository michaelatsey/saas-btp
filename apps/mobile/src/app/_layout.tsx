import { Stack, usePathname, useRouter } from "expo-router";
import { StatusBar } from "expo-status-bar";
import { useEffect, useRef, useState } from "react";
import { useColorScheme } from "react-native";

import { type Clients, ClientsContext, createClients } from "@/clients";
import { readRuntimeConfig } from "@/config/runtime-config";
import { ConfigErrorScreen } from "@/features/configuration/ConfigErrorScreen";
import { createSession, type Session } from "@/session/session";
import { SessionContext, useSessionView } from "@/session/session-context";
import { type Mode, ThemeModeContext, themes } from "@/theme/theme";

type Application = { clients: Clients; session: Session };

// null: no valid address. The variable is named in the log, and the screen below says it in French.
function startApplication(): Application | null {
  try {
    const config = readRuntimeConfig();
    const session = createSession({ config });
    return { session, clients: createClients(config, undefined, session.identityToken) };
  } catch (error) {
    console.error(error instanceof Error ? error.message : error);
    return null;
  }
}

/** The session's own listening, and the way to the screen that says why a return did not sign the person in. */
function SessionLinks({ session }: { session: Session }) {
  const router = useRouter();
  const pathname = usePathname();
  const { returns } = useSessionView(session);
  const shown = useRef(0);
  useEffect(() => session.start(), [session]);
  // The router opens that screen itself on a return, unless it missed the opening link, which it waits
  // for 150 ms only.
  useEffect(() => {
    if (returns === shown.current) return;
    shown.current = returns;
    if (pathname !== "/sign-in") router.navigate("/sign-in");
  }, [returns, pathname, router]);
  return null;
}

/**
 * The application's root: the device's colour scheme, the configuration, the session and the clients,
 * then the routes. Without a valid configuration the error replaces the navigator, so no link reaches a
 * route. The router provides the safe area's context.
 */
export default function RootLayout() {
  const mode: Mode = useColorScheme() === "dark" ? "dark" : "light";
  const [application] = useState(startApplication);
  return (
    <ThemeModeContext value={mode}>
      <StatusBar style={mode === "dark" ? "light" : "dark"} />
      {application ? (
        <SessionContext value={application.session}>
          <ClientsContext value={application.clients}>
            <Stack screenOptions={{ headerShown: false, contentStyle: { backgroundColor: themes[mode].colours.background } }} />
            <SessionLinks session={application.session} />
          </ClientsContext>
        </SessionContext>
      ) : (
        <ConfigErrorScreen />
      )}
    </ThemeModeContext>
  );
}
