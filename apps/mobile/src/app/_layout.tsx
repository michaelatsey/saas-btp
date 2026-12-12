import { Stack } from "expo-router";
import { StatusBar } from "expo-status-bar";
import { useState } from "react";
import { useColorScheme } from "react-native";

import { type Clients, ClientsContext, createClients } from "@/clients";
import { readRuntimeConfig } from "@/config/runtime-config";
import { ConfigErrorScreen } from "@/features/configuration/ConfigErrorScreen";
import { type Mode, ThemeModeContext, themes } from "@/theme/theme";

// null: no valid address. The variable is named in the log, and the screen below says it in French.
function startClients(): Clients | null {
  try {
    return createClients(readRuntimeConfig());
  } catch (error) {
    console.error(error instanceof Error ? error.message : error);
    return null;
  }
}

/**
 * The application's root: the device's colour scheme, the configuration, the clients, then the routes.
 * Without a valid configuration the error replaces the navigator, so no link reaches a route. The
 * router provides the safe area's context.
 */
export default function RootLayout() {
  const mode: Mode = useColorScheme() === "dark" ? "dark" : "light";
  const [clients] = useState(startClients);
  return (
    <ThemeModeContext value={mode}>
      <StatusBar style={mode === "dark" ? "light" : "dark"} />
      {clients ? (
        <ClientsContext value={clients}>
          <Stack screenOptions={{ headerShown: false, contentStyle: { backgroundColor: themes[mode].colours.background } }} />
        </ClientsContext>
      ) : (
        <ConfigErrorScreen />
      )}
    </ThemeModeContext>
  );
}
