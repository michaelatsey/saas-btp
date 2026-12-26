import { StyleSheet, Text, View } from "react-native";

import type { SessionView } from "@/session/session";
import { useTheme } from "@/theme/theme";
import { BODY_TEXT, SECTION_TEXT, SPACE } from "@/ui/field";
import { SecondaryAction } from "@/ui/SecondaryAction";
import { StatusBadge } from "@/ui/StatusBadge";

import { ACCOUNT } from "./account-status";
import { SIGN_IN_MESSAGES } from "./sign-in-messages";

type Props = {
  account: SessionView["account"];
  /** The identity host ended the session: the person is told, and never taken from their work. */
  ended: boolean;
  onSignIn: () => void;
};

// The person's account on the first screen: its state, and the way to sign in, a secondary action
// since the screen has its own primary one (rule 6).
export function AccountCard({ account, ended, onSignIn }: Props) {
  const { colours, radius } = useTheme();
  return (
    <View style={[styles.card, { backgroundColor: colours.card, borderColor: colours.border, borderRadius: radius }]}>
      <Text role="heading" aria-level={2} style={[styles.section, { color: colours["card-foreground"] }]}>
        Votre compte
      </Text>
      <StatusBadge status={ACCOUNT[account]} testID="status-account" live />
      {ended && <Text style={[styles.body, { color: colours["card-foreground"] }]}>{SIGN_IN_MESSAGES.ended}</Text>}
      {account === "signed-out" && <SecondaryAction label="Se connecter" onPress={onSignIn} />}
    </View>
  );
}

const styles = StyleSheet.create({
  card: { gap: 12, padding: SPACE, borderWidth: 1 },
  section: { fontSize: SECTION_TEXT, fontWeight: "600" },
  body: { fontSize: BODY_TEXT },
});
