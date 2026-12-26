import type { Client } from "@saas-btp/api-client/client";
import type { ReactNode } from "react";
import { ScrollView, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";

import { PRODUCT_NAME } from "@/config/product";
import { useTheme } from "@/theme/theme";
import { ConnectionBar } from "@/ui/ConnectionBar";
import { BODY_TEXT, SECTION_TEXT, SPACE, TITLE_TEXT } from "@/ui/field";
import { PrimaryAction } from "@/ui/PrimaryAction";
import { StatusBadge } from "@/ui/StatusBadge";

import { SERVICE } from "./service-status";
import { type ReadStatus, useServiceStatus } from "./use-service-status";

type Props = {
  client: Client;
  readStatus?: ReadStatus;
  /** The account's card, another feature's: the route gives it. */
  account?: ReactNode;
};

// The first screen: the product, a welcome, the service's state, the account and one primary action at the
// bottom, full width, inside the safe area. The connection bar stays above the content.
export function HomeScreen({ client, readStatus, account }: Props) {
  const { colours, radius } = useTheme();
  const { service, check } = useServiceStatus(client, readStatus);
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
        {account}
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
