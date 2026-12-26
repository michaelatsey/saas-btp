import * as SecureStore from "expo-secure-store";

// What the session keeps on the device, in expo-secure-store alone (ADR-ARCH-059 decision 5): the
// session's tokens, the sign-in requests waiting for their return, and a digest of the last return
// handled (ADR-ARCH-088). A record that does not parse reads as absent: the person signs in again. A
// store that cannot be read throws instead, since the record may be there.

export type SecretStore = Pick<typeof SecureStore, "getItemAsync" | "setItemAsync" | "deleteItemAsync">;

export type AccessToken = { value: string; obtainedAt: number; expiresAt: number };
/** The one chain of refresh tokens, the last access token for each host, and the identity host that issued them. */
export type SessionRecord = { host: string; refreshToken: string; api?: AccessToken; identity?: AccessToken };
export type PendingSignIn = { host: string; state: string; verifier: string; startedAt: number };

const SESSION = "session";
const PENDING = "pending-sign-in";
const HANDLED = "handled-return";

const isObject = (value: unknown): value is Record<string, unknown> => typeof value === "object" && value !== null;
const isText = (value: unknown): value is string => typeof value === "string";
const isAccessToken = (value: unknown): value is AccessToken | undefined =>
  value === undefined ||
  (isObject(value) && typeof value.value === "string" && typeof value.obtainedAt === "number" && typeof value.expiresAt === "number");
const isSession = (value: unknown): value is SessionRecord =>
  isObject(value) && isText(value.host) && typeof value.refreshToken === "string" && isAccessToken(value.api) && isAccessToken(value.identity);
const isPending = (value: unknown): value is PendingSignIn[] =>
  Array.isArray(value) &&
  value.every((each) => isObject(each) && isText(each.host) && typeof each.state === "string" && typeof each.verifier === "string" && typeof each.startedAt === "number");

/** An operation of the store, tried once more when it fails. */
async function twice<T>(operation: () => Promise<T>): Promise<T> {
  try {
    return await operation();
  } catch {
    return operation();
  }
}

export function createRecords(store: SecretStore = SecureStore) {
  async function read<T>(key: string, valid: (value: unknown) => value is T): Promise<T | null> {
    const text = await twice(() => store.getItemAsync(key));
    try {
      const value: unknown = JSON.parse(text ?? "null");
      return valid(value) ? value : null;
    } catch {
      return null;
    }
  }
  const write = (key: string, value: unknown) => twice(() => store.setItemAsync(key, JSON.stringify(value)));
  const remove = (key: string) => twice(() => store.deleteItemAsync(key));
  return {
    readSession: () => read(SESSION, isSession),
    writeSession: (session: SessionRecord) => write(SESSION, session),
    deleteSession: () => remove(SESSION),
    readPending: async () => (await read(PENDING, isPending)) ?? [],
    writePending: (pending: PendingSignIn[]) => (pending.length > 0 ? write(PENDING, pending) : remove(PENDING)),
    readHandled: () => read(HANDLED, isText),
    writeHandled: (digest: string) => write(HANDLED, digest),
  };
}
