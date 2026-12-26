import { act, fireEvent, render, screen, userEvent } from "@testing-library/react-native";
import { StyleSheet } from "react-native";

import { SIGN_IN_MESSAGES } from "@/features/access-platform/sign-in-messages";
import { SignInScreen } from "@/features/access-platform/SignInScreen";
import { ThemeModeContext, themes } from "@/theme/theme";
import { BODY_TEXT, MAIN_ACTION_HEIGHT, TARGET } from "@/ui/field";

const style = (el: { props: { style?: unknown } }) => StyleSheet.flatten(el.props.style as never) ?? {};

type State = React.ComponentProps<typeof SignInScreen>["state"];

async function show(state: State, mode: "light" | "dark" = "light") {
  const onSignIn = jest.fn();
  const onLeave = jest.fn();
  const drawn = (next: State, returns: number) => (
    <ThemeModeContext value={mode}>
      <SignInScreen state={next} returns={returns} onSignIn={onSignIn} onLeave={onLeave} />
    </ThemeModeContext>
  );
  await render(drawn(state, 0));
  return { onSignIn, onLeave, change: (next: State, returns = 0) => screen.rerender(drawn(next, returns)) };
}
const advance = (ms: number) => act(async () => jest.advanceTimersByTimeAsync(ms));
const region = () => screen.getByTestId("sign-in-message-region");
const live = (el: { props: Record<string, unknown> }) => el.props["aria-live"] ?? el.props.accessibilityLiveRegion;

beforeEach(() => jest.useFakeTimers());
afterEach(() => jest.useRealTimers());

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
    await advance(500);
    const message = screen.getByTestId("sign-in-message");
    expect(message).toHaveTextContent(SIGN_IN_MESSAGES[state]);
    expect(message.props.role ?? message.props.accessibilityRole).toBe("alert");
    // The role alone is not read out on Android: the live region that holds it is, and is the only one.
    expect(region()).toContainElement(message);
    expect(live(region())).toBe("assertive");
    expect(region().props.collapsable).toBe(false);
    expect(live(message) ?? "none").toBe("none");
    expect(style(screen.getByText(SIGN_IN_MESSAGES[state])).fontSize).toBeGreaterThanOrEqual(BODY_TEXT);
    expect(screen.getByRole("button", { name: "Se connecter" })).toBeEnabled();
  });
});

it("shows it is working, and starts nothing twice", async () => {
  const user = userEvent.setup({ advanceTimers: jest.advanceTimersByTimeAsync });
  const { onSignIn } = await show("busy");
  const action = screen.getByRole("button", { name: "Se connecter" });
  expect(action).toBeBusy();
  // As a finger does: fireEvent would call the handler of the component above the disabled control.
  await user.press(action);
  expect(onSignIn).not.toHaveBeenCalled();
});

describe("the message's region", () => {
  it("is on the screen before any message, with a native view of its own", async () => {
    await show("idle");
    expect(live(region())).toBe("assertive");
    // Without it, React Native draws no native view for an empty region, and nothing is announced.
    expect(region().props.collapsable).toBe(false);
    expect(region()).toBeEmptyElement();
  });

  it("comes first on a screen opened on a problem; meanwhile the person can leave, not start again", async () => {
    const user = userEvent.setup({ advanceTimers: jest.advanceTimersByTimeAsync });
    const { onSignIn, onLeave } = await show("stale");
    const action = screen.getByRole("button", { name: "Se connecter" });
    expect(region()).toBeEmptyElement();
    expect(action).toBeBusy();
    await user.press(action);
    expect(onSignIn).not.toHaveBeenCalled();
    await user.press(screen.getByRole("button", { name: "Revenir à l’accueil" }));
    expect(onLeave).toHaveBeenCalledTimes(1);
    await advance(500);
    expect(region()).toHaveTextContent(SIGN_IN_MESSAGES.stale);
    expect(action).not.toBeBusy();
    await user.press(action);
    expect(onSignIn).toHaveBeenCalledTimes(1);
  });

  it("takes at once the message of an attempt that lasted", async () => {
    const { change } = await show("idle");
    await change("busy");
    const attempt = region();
    await advance(500);
    await change("closed");
    expect(region()).toBe(attempt);
    expect(attempt).toHaveTextContent(SIGN_IN_MESSAGES.closed);
    expect(screen.getByRole("button", { name: "Se connecter" })).not.toBeBusy();
  });

  it("gives the last attempt's message alone when another begins during the wait", async () => {
    const { change } = await show("idle");
    await change("busy");
    await change("offline");
    await advance(300);
    await change("busy", 0);
    await change("stale", 1);
    await advance(300);
    expect(region()).toBeEmptyElement();
    await advance(200);
    expect(region()).toHaveTextContent(SIGN_IN_MESSAGES.stale);
    expect(screen.queryByText(SIGN_IN_MESSAGES.offline)).toBeNull();
  });

  it("holds another exact text for the same problem, the screen left and opened again included", async () => {
    const texts: string[] = [];
    for (let i = 0; i < 6; i++) {
      await show("offline");
      await advance(500);
      texts.push(screen.getByTestId("sign-in-message-text").props.children);
      await screen.unmount();
    }
    expect(new Set(texts).size).toBe(6);
    expect(new Set(texts.map((text) => text.trim()))).toEqual(new Set([SIGN_IN_MESSAGES.offline]));
  });
});
