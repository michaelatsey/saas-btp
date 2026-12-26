import { useNetInfo } from "@react-native-community/netinfo";
import type { Client } from "@saas-btp/api-client/client";
import { act, fireEvent, render, screen, within } from "@testing-library/react-native";
import type { ReactNode } from "react";
import { Pressable, ScrollView, StyleSheet, Text, View } from "react-native";

import type { ApiStatus } from "@/features/home/api-status";
import { HomeScreen } from "@/features/home/HomeScreen";
import { SERVICE } from "@/features/home/service-status";
import { type Mode, ThemeModeContext, themes } from "@/theme/theme";
import { BODY_TEXT, ICON, MAIN_ACTION_HEIGHT } from "@/ui/field";
import { CONNECTION, type Status, SYNC } from "@/ui/status";

// The components the screen draws. React Native's index loads a component's modules when its export is
// first read: read here, on import, which has no time limit, and not by the first test's render, whose
// limit of 5 s they can exceed when Jest has no transform cache, as on CI (issue #471).
void [Pressable, ScrollView, Text, View];

const client = {} as Client;
const netInfo = useNetInfo as jest.MockedFunction<typeof useNetInfo>;

function connected(isConnected: boolean | null) {
  netInfo.mockReturnValue({ ...netInfo.getMockImplementation?.(), isConnected } as ReturnType<typeof useNetInfo>);
}

function wrapper(mode: Mode) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <ThemeModeContext.Provider value={mode}>{children}</ThemeModeContext.Provider>;
  };
}

/** A deferred status reading: the screen shows "checking" until the test answers. */
function deferred() {
  let answer!: (s: ApiStatus) => void;
  const readStatus = jest.fn(() => new Promise<ApiStatus>((resolve) => (answer = resolve)));
  return { readStatus, answer: (s: ApiStatus) => act(async () => answer(s)) };
}

async function show(mode: Mode, status: ApiStatus | "checking") {
  const { readStatus, answer } = deferred();
  await render(<HomeScreen client={client} readStatus={readStatus} />, { wrapper: wrapper(mode) });
  if (status !== "checking") await answer(status);
  return { readStatus, answer };
}

const style = (el: { props: { style?: unknown } }) => StyleSheet.flatten(el.props.style as never) ?? {};

/** Which icon is drawn: lucide-react-native names it in the SVG's className, lucide-<kebab name>. */
function iconClass(status: Status): string {
  const name = (status.Icon as { displayName?: string }).displayName!;
  return `lucide-${name.replace(/([a-z0-9])([A-Z])/g, "$1-$2").toLowerCase()}`;
}

/** A badge drawn as rule 5 asks: its icon, its word, its tone's pair, in the mode's theme. */
async function expectBadge(testID: string, status: Status, mode: Mode) {
  const colours = themes[mode].colours;
  const badge = screen.getByTestId(testID);
  const background = colours[status.tone];
  const foreground = colours[`${status.tone}-foreground`];
  expect(style(badge).backgroundColor).toBe(background);
  const word = within(badge).getByText(status.word);
  expect(style(word).color).toBe(foreground);
  expect(style(word).fontSize).toBeGreaterThanOrEqual(BODY_TEXT);
  const icon = screen.getByTestId(`${testID}-icon`, { includeHiddenElements: true });
  expect(badge).toContainElement(icon);
  const iconProps = icon.props as Record<string, unknown>;
  expect([iconProps.width, iconProps.height]).toEqual([ICON, ICON]);
  expect(iconProps.stroke ?? iconProps.color).toBe(foreground);
  expect((iconProps.className as string).split(" ")).toContain(iconClass(status));
}

beforeEach(() => connected(true));

// First in the file: a module loads once, so only the first render can show what was left to load.
it("finds every module it draws with already loaded, so no test's time limit pays for it", async () => {
  const loaded = new Set(Object.keys(require.cache));
  await show("light", "available");
  expect(Object.keys(require.cache).filter((path) => !loaded.has(path))).toEqual([]);
});

describe.each(["light", "dark"] as const)("the first screen, %s", (mode) => {
  it("is in French, with one primary action at the bottom, 56 high, and body text of 18", async () => {
    await show(mode, "available");
    expect(screen.getByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
    expect(screen.getByRole("heading", { name: "État du service" })).toBeOnTheScreen();
    expect(screen.getAllByRole("button")).toHaveLength(1);
    const action = screen.getByRole("button", { name: "Vérifier à nouveau" });
    expect(style(action).height).toBe(MAIN_ACTION_HEIGHT);
    expect(style(action).width).toBe("100%");
    expect(style(action).backgroundColor).toBe(themes[mode].colours.primary);
    // At the bottom: the action's container is the screen's last child, after the content.
    const bottom = screen.getByTestId("bottom-actions");
    expect(bottom).toContainElement(action);
    const screenRoot = screen.getByTestId("content").parent!;
    const children = screenRoot.children.filter((c) => typeof c !== "string");
    expect(children[children.length - 1]).toBe(bottom);
  });

  it("draws every text at 18 or more", async () => {
    await show(mode, "unavailable");
    const texts: ReturnType<typeof screen.getByTestId>[] = [];
    const walk = (node: ReturnType<typeof screen.getByTestId>) => {
      if (node.type === "Text") texts.push(node);
      for (const child of node.children) if (typeof child !== "string") walk(child);
    };
    walk(screen.container);
    expect(texts.length).toBeGreaterThan(0);
    for (const t of texts) expect(style(t).fontSize).toBeGreaterThanOrEqual(BODY_TEXT);
  });

  for (const state of ["available", "unavailable", "checking"] as const) {
    it(`shows the service ${state} by its colour, icon and word`, async () => {
      await show(mode, state);
      await expectBadge("status-service", SERVICE[state], mode);
      const action = screen.getByRole("button", { name: "Vérifier à nouveau" });
      if (state === "checking") {
        expect(action).toBeBusy();
        // Announced as inactive while it works.
        expect(action).toBeDisabled();
      } else {
        expect(action).not.toBeBusy();
        expect(action).toBeEnabled();
      }
    });
  }

  for (const [isConnected, state] of [
    [true, "online"],
    [false, "offline"],
    [null, "unknown"],
  ] as const) {
    it(`shows the connection ${state} and the synchronisation, never blocking the work`, async () => {
      connected(isConnected);
      await show(mode, "available");
      await expectBadge("status-connection", CONNECTION[state], mode);
      await expectBadge("status-sync", SYNC.inactive, mode);
      expect(screen.getByText("Bienvenue")).toBeOnTheScreen();
      expect(screen.getByRole("button", { name: "Vérifier à nouveau" })).toBeEnabled();
      if (state === "offline") expect(screen.getByText("Vous pouvez continuer à travailler.")).toBeOnTheScreen();
    });
  }
});

it("tells a state not known yet by the info tone, and what needs care by the warning tone", () => {
  expect([SERVICE.checking.tone, CONNECTION.unknown.tone]).toEqual(["info", "info"]);
  expect([SERVICE.unavailable.tone, CONNECTION.offline.tone, SYNC.inactive.tone]).toEqual(["warning", "warning", "warning"]);
});

it("separates the connection bar from the content by the divider", async () => {
  await show("light", "available");
  expect(style(screen.getByTestId("connection-bar")).borderBottomColor).toBe(themes.light.colours.divider);
});

it("reads the service again from its primary action", async () => {
  const { readStatus, answer } = await show("light", "available");
  await fireEvent.press(screen.getByRole("button", { name: "Vérifier à nouveau" }));
  expect(await screen.findByText("Vérification en cours")).toBeOnTheScreen();
  await answer("unavailable");
  expect(screen.getByText("Indisponible")).toBeOnTheScreen();
  expect(readStatus).toHaveBeenCalledTimes(2);
});

it("shows the service unavailable when a reading fails, and stays usable", async () => {
  const readStatus = jest.fn(() => Promise.reject(new Error("unexpected")));
  await render(<HomeScreen client={client} readStatus={readStatus} />, { wrapper: wrapper("light") });
  expect(await screen.findByText("Indisponible")).toBeOnTheScreen();
  const action = screen.getByRole("button", { name: "Vérifier à nouveau" });
  expect(action).toBeEnabled();
  await fireEvent.press(action);
  expect(await screen.findByText("Indisponible")).toBeOnTheScreen();
  expect(readStatus).toHaveBeenCalledTimes(2);
});
