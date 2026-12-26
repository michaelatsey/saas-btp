import { fireEvent, render, screen, userEvent } from "@testing-library/react-native";
import { StyleSheet } from "react-native";

import { SIGN_IN_MESSAGES } from "@/features/access-platform/sign-in-messages";
import { SignInScreen } from "@/features/access-platform/SignInScreen";
import { ThemeModeContext, themes } from "@/theme/theme";
import { BODY_TEXT, MAIN_ACTION_HEIGHT, TARGET } from "@/ui/field";

const style = (el: { props: { style?: unknown } }) => StyleSheet.flatten(el.props.style as never) ?? {};

async function show(state: React.ComponentProps<typeof SignInScreen>["state"], mode: "light" | "dark" = "light") {
  const onSignIn = jest.fn();
  const onLeave = jest.fn();
  await render(
    <ThemeModeContext value={mode}>
      <SignInScreen state={state} onSignIn={onSignIn} onLeave={onLeave} />
    </ThemeModeContext>,
  );
  return { onSignIn, onLeave };
}

describe.each(["light", "dark"] as const)("the sign-in screen, %s", (mode) => {
  it("says what will be asked, with one primary action at the bottom", async () => {
    const { onSignIn, onLeave } = await show("idle", mode);
    expect(screen.getByRole("heading", { name: "Se connecter" })).toBeOnTheScreen();
    expect(screen.getByText("Vous allez saisir votre numéro de téléphone ou votre adresse e-mail, puis le code reçu.")).toBeOnTheScreen();
    expect(screen.queryByTestId("sign-in-message")).not.toBeOnTheScreen();
    const action = screen.getByRole("button", { name: "Se connecter" });
    expect(style(action)).toMatchObject({ height: MAIN_ACTION_HEIGHT, width: "100%", backgroundColor: themes[mode].colours.primary });
    expect(screen.getByTestId("bottom-actions")).toContainElement(action);
    await fireEvent.press(action);
    expect(onSignIn).toHaveBeenCalledTimes(1);

    const leave = screen.getByRole("button", { name: "Revenir à l’accueil" });
    expect(style(leave).minHeight).toBeGreaterThanOrEqual(TARGET);
    expect(style(leave).backgroundColor).not.toBe(themes[mode].colours.primary);
    await fireEvent.press(leave);
    expect(onLeave).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId("status-connection")).toBeOnTheScreen();
  });

  it.each(Object.keys(SIGN_IN_MESSAGES) as (keyof typeof SIGN_IN_MESSAGES)[])("says what to do next: %s", async (state) => {
    await show(state, mode);
    const message = screen.getByTestId("sign-in-message");
    expect(message).toHaveTextContent(SIGN_IN_MESSAGES[state]);
    // Announced when it appears.
    expect(message.props.role ?? message.props.accessibilityRole).toBe("alert");
    // The role alone is not read out on Android: the live region is.
    expect(message.props["aria-live"] ?? message.props.accessibilityLiveRegion).toBe("assertive");
    expect(style(screen.getByText(SIGN_IN_MESSAGES[state])).fontSize).toBeGreaterThanOrEqual(BODY_TEXT);
    expect(screen.getByRole("button", { name: "Se connecter" })).toBeEnabled();
  });
});

it("shows it is working, and starts nothing twice", async () => {
  const { onSignIn } = await show("busy");
  const action = screen.getByRole("button", { name: "Se connecter" });
  expect(action).toBeBusy();
  // As a finger does: fireEvent would call the handler of the component above the disabled control.
  await userEvent.press(action);
  expect(onSignIn).not.toHaveBeenCalled();
});
