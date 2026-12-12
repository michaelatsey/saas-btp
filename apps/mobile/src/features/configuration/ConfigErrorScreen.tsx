import { StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";

import { useTheme } from "@/theme/theme";
import { ConnectionBar } from "@/ui/ConnectionBar";
import { BODY_TEXT, SPACE, TITLE_TEXT } from "@/ui/field";

// Shown when the build carries no valid address (src/config/runtime-config.ts); the variable is named in the log.
// The connection bar stays visible, as on every screen; there is nothing to do here but say so, so
// the screen offers no action.
export function ConfigErrorScreen() {
  const { colours } = useTheme();
  return (
    <SafeAreaView testID="config-error" style={[styles.screen, { backgroundColor: colours.background }]}>
      <ConnectionBar />
      <View style={styles.content}>
        <Text role="heading" aria-level={1} style={[styles.title, { color: colours.foreground }]}>
          L’application est mal configurée
        </Text>
        <Text style={[styles.body, { color: colours.foreground }]}>
          Elle ne connaît pas l’adresse du service. Prévenez la personne qui vous l’a installée.
        </Text>
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  content: { gap: 16, padding: SPACE },
  title: { fontSize: TITLE_TEXT, fontWeight: "700" },
  body: { fontSize: BODY_TEXT },
});
