import type { Client } from "@saas-btp/api-client/client";
import { useCallback, useEffect, useRef, useState } from "react";
import { ScrollView, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";

import { PRODUCT_NAME } from "../../config/product";
import { type ApiStatus, readApiStatus } from "../api-status";
import { useTheme } from "../theme/theme";
import { ConnectionBar } from "../ui/ConnectionBar";
import { BODY_TEXT, SECTION_TEXT, SPACE, TITLE_TEXT } from "../ui/field";
import { PrimaryAction } from "../ui/PrimaryAction";
import { SERVICE, type ServiceState } from "../ui/status";
import { StatusBadge } from "../ui/StatusBadge";

type Props = { client: Client; readStatus?: (client: Client) => Promise<ApiStatus> };

// The first screen: the product, a welcome, the service's state and one primary action at the
// bottom, full width, inside the safe area. The connection bar stays above the content.
export function HomeScreen({ client, readStatus = readApiStatus }: Props) {
  const { colours, radius } = useTheme();
  const [service, setService] = useState<ServiceState>("checking");
  const shown = useRef(true);

  // A reading that fails in any way is "unavailable", so the screen never stays on "checking".
  const read = useCallback(() => readStatus(client).catch((): ApiStatus => "unavailable"), [client, readStatus]);

  // The first reading, once the screen is shown: the state starts as "checking".
  useEffect(() => {
    shown.current = true;
    void read().then((status) => shown.current && setService(status));
    return () => {
      shown.current = false;
    };
  }, [read]);

  const check = useCallback(async () => {
    setService("checking");
    const status = await read();
    if (shown.current) setService(status);
  }, [read]);

  const status = SERVICE[service];
  return (
    <SafeAreaView edges={["top", "right", "bottom", "left"]} style={[styles.screen, { backgroundColor: colours.background }]}>
      <ConnectionBar />
      <ScrollView testID="content" contentContainerStyle={styles.content}>
        <Text style={[styles.product, { color: colours["muted-foreground"] }]}>{PRODUCT_NAME}</Text>
        <Text role="heading" aria-level={1} style={[styles.title, { color: colours.foreground }]}>
          Bienvenue
        </Text>
        <Text style={[styles.body, { color: colours.foreground }]}>
          Suivez vos chantiers au même endroit : contrôles sécurité, non-conformités et actions à mener.
        </Text>
        <View style={[styles.card, { backgroundColor: colours.card, borderColor: colours.border, borderRadius: radius }]}>
          <Text role="heading" aria-level={2} style={[styles.section, { color: colours["card-foreground"] }]}>
            État du service
          </Text>
          <StatusBadge status={status} testID="status-service" live />
          {status.sentence && <Text style={[styles.body, { color: colours["card-foreground"] }]}>{status.sentence}</Text>}
        </View>
      </ScrollView>
      <View testID="bottom-actions" style={styles.bottom}>
        <PrimaryAction label="Vérifier à nouveau" busy={service === "checking"} onPress={() => void check()} />
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  content: { gap: 16, padding: SPACE },
  product: { fontSize: BODY_TEXT, fontWeight: "600" },
  title: { fontSize: TITLE_TEXT, fontWeight: "700" },
  section: { fontSize: SECTION_TEXT, fontWeight: "600" },
  body: { fontSize: BODY_TEXT },
  card: { gap: 12, padding: SPACE, borderWidth: 1 },
  bottom: { padding: SPACE },
});
