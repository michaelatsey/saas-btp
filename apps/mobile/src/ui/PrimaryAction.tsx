import { LoaderCircle } from "lucide-react-native";
import { useState } from "react";
import { Pressable, StyleSheet, Text } from "react-native";

import { useTheme } from "../theme/theme";
import { BODY_TEXT, ICON, MAIN_ACTION_HEIGHT } from "./field";

type Props = { label: string; onPress: () => void; busy?: boolean; testID?: string };

// The one primary action of a screen (rule 6): full width, 56 high, primary-foreground on primary.
// Focused (by the keyboard on the web screen check), it draws an opaque 3px outline in `ring`.
export function PrimaryAction({ label, onPress, busy = false, testID = "primary-action" }: Props) {
  const { colours, radius } = useTheme();
  const [focused, setFocused] = useState(false);
  return (
    <Pressable
      testID={testID}
      role="button"
      aria-label={label}
      aria-busy={busy}
      // Announced as inactive while it works, and still focusable, so the keyboard keeps its place.
      aria-disabled={busy}
      onPress={busy ? undefined : onPress}
      onFocus={() => setFocused(true)}
      onBlur={() => setFocused(false)}
      style={[
        styles.action,
        { backgroundColor: colours.primary, borderRadius: radius },
        focused && { outlineColor: colours.ring, outlineStyle: "solid", outlineWidth: 3, outlineOffset: 2 },
      ]}
    >
      {busy && <LoaderCircle testID={`${testID}-busy-icon`} size={ICON} color={colours["primary-foreground"]} aria-hidden />}
      <Text style={[styles.label, { color: colours["primary-foreground"] }]}>{label}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  action: {
    width: "100%",
    height: MAIN_ACTION_HEIGHT,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: 8,
    paddingHorizontal: 16,
  },
  label: { fontSize: BODY_TEXT, fontWeight: "600" },
});
