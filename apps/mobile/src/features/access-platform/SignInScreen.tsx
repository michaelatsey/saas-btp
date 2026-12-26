import { TriangleAlert } from "lucide-react-native";
import { ScrollView, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";

import type { SignInState } from "@/session/session";
import { useTheme } from "@/theme/theme";
import { ConnectionBar } from "@/ui/ConnectionBar";
import { BODY_TEXT, ICON, SPACE, TITLE_TEXT } from "@/ui/field";
import { PrimaryAction } from "@/ui/PrimaryAction";
import { SecondaryAction } from "@/ui/SecondaryAction";

import { SIGN_IN_MESSAGES } from "./sign-in-messages";

type Props = { state: SignInState; onSignIn: () => void; onLeave: () => void };

// Before and after the identity host's pages, which ask for the contact and the code: what will be
// asked, what went wrong if anything did, and one primary action (BP-002 contract.md §6, §7).
export function SignInScreen({ state, onSignIn, onLeave }: Props) {
  const { colours, radius } = useTheme();
  const message = state === "idle" || state === "busy" ? undefined : SIGN_IN_MESSAGES[state];
  return (
    <SafeAreaView edges={["top", "right", "bottom", "left"]} style={[styles.screen, { backgroundColor: colours.background }]}>
      <ConnectionBar />
      <ScrollView testID="content" contentContainerStyle={styles.content}>
        <Text role="heading" aria-level={1} style={[styles.title, { color: colours.foreground }]}>
          Se connecter
        </Text>
        <Text style={[styles.body, { color: colours.foreground }]}>
          Vous allez saisir votre numéro de téléphone ou votre adresse e-mail, puis le code reçu.
        </Text>
        {message && (
          <View testID="sign-in-message" role="alert" aria-live="assertive" style={[styles.message, { backgroundColor: colours.warning, borderRadius: radius }]}>
            <TriangleAlert testID="sign-in-message-icon" size={ICON} color={colours["warning-foreground"]} aria-hidden />
            <Text style={[styles.messageText, { color: colours["warning-foreground"] }]}>{message}</Text>
          </View>
        )}
        <SecondaryAction label="Revenir à l’accueil" onPress={onLeave} />
      </ScrollView>
      <View testID="bottom-actions" style={styles.bottom}>
        <PrimaryAction label="Se connecter" busy={state === "busy"} onPress={onSignIn} />
      </View>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  content: { gap: 16, padding: SPACE },
  title: { fontSize: TITLE_TEXT, fontWeight: "700" },
  body: { fontSize: BODY_TEXT },
  message: { flexDirection: "row", alignItems: "flex-start", gap: 12, padding: SPACE },
  messageText: { flex: 1, fontSize: BODY_TEXT, fontWeight: "600" },
  bottom: { padding: SPACE },
});
