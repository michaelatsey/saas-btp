import { StatusBar } from "expo-status-bar";
import { useMemo } from "react";
import { useColorScheme } from "react-native";
import { SafeAreaProvider } from "react-native-safe-area-context";

import { createClients } from "./clients";
import { readRuntimeConfig } from "./config";
import { ConfigErrorScreen } from "./screens/ConfigErrorScreen";
import { HomeScreen } from "./screens/HomeScreen";
import { type Mode, ThemeModeContext } from "./theme/theme";

type Props = { extra?: Record<string, unknown> };

/** The application's root: the device's colour scheme, the configuration, the first screen. */
export default function App() {
  return <Root />;
}

/** The root, given the build's `extra` (src/config.ts reads it from expo-constants when absent). */
export function Root({ extra }: Props) {
  const mode: Mode = useColorScheme() === "dark" ? "dark" : "light";
  const clients = useMemo(() => {
    try {
      return createClients(readRuntimeConfig(extra));
    } catch (error) {
      console.error(error instanceof Error ? error.message : error);
      return null;
    }
  }, [extra]);
  return (
    <SafeAreaProvider>
      <ThemeModeContext.Provider value={mode}>
        <StatusBar style={mode === "dark" ? "light" : "dark"} />
        {clients ? <HomeScreen client={clients.api} /> : <ConfigErrorScreen />}
      </ThemeModeContext.Provider>
    </SafeAreaProvider>
  );
}
