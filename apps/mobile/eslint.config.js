// Expo's flat config (https://docs.expo.dev/guides/using-eslint/).
const { defineConfig, globalIgnores } = require("eslint/config");
const expoConfig = require("eslint-config-expo/flat");

const boundaries = require("./eslint/boundaries");

module.exports = defineConfig([
  expoConfig,
  boundaries,
  globalIgnores(["dist/**", ".expo/**", "android/**", "test-results/**", "playwright-report/**"]),
]);
