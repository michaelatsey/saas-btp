import NetInfo from "@react-native-community/netinfo";

const WAIT_MS = 5_000;

/**
 * Whether the device is connected to a network, as the connection bar says it. A state not known yet is
 * waited for; one that stays unknown counts as no connection, so nothing is sent on a guess.
 */
export async function isConnected(): Promise<boolean> {
  const { isConnected: known } = await NetInfo.fetch();
  if (typeof known === "boolean") return known;
  return new Promise((resolve) => {
    let stop: (() => void) | undefined;
    let settled = false;
    const settle = (connected: boolean) => {
      settled = true;
      clearTimeout(timer);
      stop?.();
      resolve(connected);
    };
    const timer = setTimeout(() => settle(false), WAIT_MS);
    stop = NetInfo.addEventListener((state) => {
      if (!settled && typeof state.isConnected === "boolean") settle(state.isConnected);
    });
    // The first state can come before `stop` is known.
    if (settled) stop();
  });
}
