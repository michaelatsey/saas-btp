// The native modules' Jest mocks their packages ship:
// - NetInfo's jest/netinfo-mock.js, its hooks and methods as jest.fn() with a connected state;
// - react-native-safe-area-context's jest/mock, whose provider renders its children with fixed insets
//   (the native provider renders nothing until the platform reports them).
import mockNetInfo from "@react-native-community/netinfo/jest/netinfo-mock.js";
import mockSafeAreaContext from "react-native-safe-area-context/jest/mock";

jest.mock("@react-native-community/netinfo", () => mockNetInfo);
jest.mock("react-native-safe-area-context", () => mockSafeAreaContext);
