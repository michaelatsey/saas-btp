// The native modules' Jest mocks their packages ship:
// - NetInfo's jest/netinfo-mock.js, its hooks and methods as jest.fn() with a connected state;
// - react-native-safe-area-context's jest/mock, whose provider renders its children with fixed insets
//   (the native provider renders nothing until the platform reports them).
// expo-secure-store and expo-crypto ship none: a store in memory, and Node's own SHA-256 and random bytes.
import mockNetInfo from "@react-native-community/netinfo/jest/netinfo-mock.js";
import mockSafeAreaContext from "react-native-safe-area-context/jest/mock";

jest.mock("@react-native-community/netinfo", () => mockNetInfo);
jest.mock("react-native-safe-area-context", () => mockSafeAreaContext);

jest.mock("expo-secure-store", () => {
  const values = new Map<string, string>();
  return {
    getItemAsync: async (key: string) => values.get(key) ?? null,
    setItemAsync: async (key: string, value: string) => void values.set(key, value),
    deleteItemAsync: async (key: string) => void values.delete(key),
  };
});
jest.mock("expo-crypto", () => {
  const { createHash, randomFillSync } = jest.requireActual("node:crypto");
  return {
    CryptoDigestAlgorithm: { SHA256: "SHA-256" },
    CryptoEncoding: { BASE64: "base64", HEX: "hex" },
    getRandomValues: (array: Uint8Array) => randomFillSync(array),
    digestStringAsync: async (_algorithm: string, text: string, { encoding }: { encoding: "base64" | "hex" }) =>
      createHash("sha256").update(text).digest(encoding),
  };
});
