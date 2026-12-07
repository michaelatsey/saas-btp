// Unit tests (Jest with jest-expo, React Native Testing Library), on the Android preset: the
// application is Android only (ADR-ARCH-059 decision 2). jest-expo's transformIgnorePatterns already
// transform pnpm's node_modules/.pnpm; the client packages and design/registry.json sit outside
// node_modules and are transformed as the application's own files.
/** @type {import('jest').Config} */
module.exports = {
  preset: "jest-expo/android",
  setupFiles: ["<rootDir>/jest.setup.ts"],
  testMatch: ["<rootDir>/tests/**/*.test.ts?(x)"],
  // lucide-react-native's react-native entry is an .mjs file, which jest-expo's transform does not
  // match: Jest loads the package's CommonJS build, the one Node's require resolves.
  moduleNameMapper: { "^lucide-react-native$": require.resolve("lucide-react-native") },
};
