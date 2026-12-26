import { useState } from "react";
import { Pressable, StyleSheet, Text } from "react-native";

import { useTheme } from "@/theme/theme";
import { BODY_TEXT, TARGET } from "./field";

type Props = { label: string; onPress: () => void; testID?: string };

// An action beside the screen's primary one (rule 6): a full touch target, outlined and not filled, so
// the two are told apart. Focused, it draws the same opaque outline as the primary action.
export function SecondaryAction({ label, onPress, testID = "secondary-action" }: Props) {
  const { colours, radius } = useTheme();
  const [focused, setFocused] = useState(false);
  return (
    <Pressable
      testID={testID}
      role="button"
      aria-label={label}
      onPress={onPress}
      onFocus={() => setFocused(true)}
      onBlur={() => setFocused(false)}
      style={[
        styles.action,
        { backgroundColor: colours.background, borderColor: colours.border, borderRadius: radius },
        focused && { outlineColor: colours.ring, outlineStyle: "solid", outlineWidth: 3, outlineOffset: 2 },
      ]}
    >
      <Text style={[styles.label, { color: colours.foreground }]}>{label}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  action: { minHeight: TARGET, alignItems: "center", justifyContent: "center", paddingHorizontal: 16, paddingVertical: 8, borderWidth: 1 },
  label: { fontSize: BODY_TEXT, fontWeight: "600" },
});
