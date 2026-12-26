import NetInfo, { type NetInfoState } from "@react-native-community/netinfo";

import { isConnected } from "@/session/connection";

const state = (known: boolean | null) => ({ type: "unknown", isConnected: known }) as unknown as NetInfoState;

let listener: ((state: NetInfoState) => void) | undefined;
const stopped = jest.fn();

/** What the device says at once, then what it tells a listener. */
function device(known: boolean | null, toListener?: boolean | null) {
  jest.spyOn(NetInfo, "fetch").mockResolvedValue(state(known));
  jest.spyOn(NetInfo, "addEventListener").mockImplementation((watch) => {
    listener = watch;
    if (toListener !== undefined) watch(state(toListener));
    return stopped;
  });
}

beforeEach(() => {
  jest.useFakeTimers();
  listener = undefined;
  stopped.mockClear();
});

afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

it.each([true, false])("gives a connection already known: %s", async (known) => {
  device(known);
  expect(await isConnected()).toBe(known);
  expect(listener).toBeUndefined();
});

it.each([true, false])("waits for a connection not known yet, then gives it: %s", async (known) => {
  device(null);
  const settled = jest.fn();
  const answer = isConnected().then(settled);
  await jest.advanceTimersByTimeAsync(1_000);
  listener?.(state(null));
  await jest.advanceTimersByTimeAsync(1_000);
  expect(settled).not.toHaveBeenCalled();
  listener?.(state(known));
  await answer;
  expect(settled).toHaveBeenCalledWith(known);
  expect(stopped).toHaveBeenCalledTimes(1);
});

it("gives a state that comes before the listening is known, and stops it", async () => {
  device(null, true);
  expect(await isConnected()).toBe(true);
  expect(stopped).toHaveBeenCalledTimes(1);
});

it("counts a connection that stays unknown as none", async () => {
  device(null);
  const answer = isConnected();
  await jest.advanceTimersByTimeAsync(5_000);
  expect(await answer).toBe(false);
  expect(stopped).toHaveBeenCalledTimes(1);
});
