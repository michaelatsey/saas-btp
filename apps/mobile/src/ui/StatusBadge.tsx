import { StyleSheet, Text, View } from "react-native";

import { useTheme } from "../theme/theme";
import { BODY_TEXT, ICON } from "./field";
import type { Status } from "./status";

type Props = {
  status: Status;
  testID: string;
  /** A badge whose state changes while the screen is open is announced (role status, polite). */
  live?: boolean;
};

// A status by its colour, its icon and its French word (rule 5): the icon and the word drawn in
// `<tone>-foreground` on `<tone>`. The icon's colour is the SVG's stroke (lucide-react-native).
export function StatusBadge({ status, testID, live = false }: Props) {
  const { colours, radius } = useTheme();
  const background = colours[status.tone];
  const foreground = colours[`${status.tone}-foreground`];
  const { Icon } = status;
  return (
    <View
      testID={testID}
      {...(live && { role: "status" as const, "aria-live": "polite" as const })}
      style={[styles.badge, { backgroundColor: background, borderRadius: radius }]}
    >
      <Icon testID={`${testID}-icon`} size={ICON} color={foreground} aria-hidden />
      <Text style={[styles.word, { color: foreground }]}>{status.word}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  badge: {
    flexDirection: "row",
    alignItems: "center",
    alignSelf: "flex-start",
    flexShrink: 1,
    gap: 8,
    paddingHorizontal: 12,
    paddingVertical: 8,
  },
  word: { fontSize: BODY_TEXT, fontWeight: "600", flexShrink: 1 },
});
