import { useNetInfo } from "@react-native-community/netinfo";
import { StyleSheet, Text, View } from "react-native";

import { useTheme } from "../theme/theme";
import { BODY_TEXT, SPACE } from "./field";
import { CONNECTION, connectionState, SYNC } from "./status";
import { StatusBadge } from "./StatusBadge";

// The connection and synchronisation state, always visible above the content, in words: never a
// modal, never in the way of the work (design/field-interface-rules.md, "The field application").
export function ConnectionBar() {
  const { colours } = useTheme();
  const connection = CONNECTION[connectionState(useNetInfo().isConnected)];
  return (
    <View testID="connection-bar" style={[styles.bar, { backgroundColor: colours.background, borderBottomColor: colours.border }]}>
      <StatusBadge status={connection} testID="status-connection" live />
      {connection.sentence && <Text style={[styles.sentence, { color: colours.foreground }]}>{connection.sentence}</Text>}
      <StatusBadge status={SYNC.inactive} testID="status-sync" />
    </View>
  );
}

const styles = StyleSheet.create({
  bar: { gap: 8, paddingHorizontal: SPACE, paddingVertical: 12, borderBottomWidth: 1 },
  sentence: { fontSize: BODY_TEXT },
});
