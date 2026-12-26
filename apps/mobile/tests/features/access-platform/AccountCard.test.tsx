import { fireEvent, render, screen } from "@testing-library/react-native";
import { StyleSheet } from "react-native";

import { AccountCard } from "@/features/access-platform/AccountCard";
import { ThemeModeContext, themes } from "@/theme/theme";
import { TARGET } from "@/ui/field";

async function show(props: Omit<React.ComponentProps<typeof AccountCard>, "onSignIn">, mode: "light" | "dark") {
  const onSignIn = jest.fn();
  await render(
    <ThemeModeContext value={mode}>
      <AccountCard {...props} onSignIn={onSignIn} />
    </ThemeModeContext>,
  );
  return onSignIn;
}

describe.each(["light", "dark"] as const)("the account's card, %s", (mode) => {
  it.each([
    ["signed-in", "Connecté", "success", false],
    ["signed-out", "Non connecté", "warning", true],
    ["loading", "Vérification du compte", "warning", false],
  ] as const)("%s: a colour, an icon and a word", async (account, word, tone, offers) => {
    const onSignIn = await show({ account, ended: false }, mode);
    expect(screen.getByRole("heading", { name: "Votre compte" })).toBeOnTheScreen();
    expect(screen.getByText(word)).toBeOnTheScreen();
    expect(screen.getByTestId("status-account-icon", { includeHiddenElements: true })).toBeOnTheScreen();
    expect(StyleSheet.flatten(screen.getByTestId("status-account").props.style).backgroundColor).toBe(themes[mode].colours[tone]);
    const action = screen.queryByRole("button", { name: "Se connecter" });
    expect(action !== null).toBe(offers);
    if (action) {
      expect(StyleSheet.flatten(action.props.style as never)).toMatchObject({ minHeight: TARGET });
      await fireEvent.press(action);
      expect(onSignIn).toHaveBeenCalledTimes(1);
    }
  });

  it("asks to sign in again when the session ended", async () => {
    await show({ account: "signed-out", ended: true }, mode);
    expect(screen.getByText("Votre session est terminée. Connectez-vous à nouveau.")).toBeOnTheScreen();
  });
});
