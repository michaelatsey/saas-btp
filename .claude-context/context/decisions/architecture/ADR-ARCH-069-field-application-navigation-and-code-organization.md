# ADR-ARCH-069 — The field application's navigation and code organization: Expo Router, one folder per business process, import boundaries checked by lint

Status: accepted
Date: 2026-12-12
Refs: issue #412; ADR-ARCH-059 decisions 1, 2, 5 and 11; ADR-ARCH-063; #322; #364.

## Context
`apps/mobile` (Expo SDK 58: `expo` 58.1.1, `react-native` 0.88.1, `react` 19.3.0) had two screens, no
navigation library and no written organization: `src/App.tsx` chose between the two screens,
`src/screens/` held them by type, and three modules sat at the root of `src/`. The sign-in (#322) and
the offline screens (#364) come next. The maintainer's direction (2026-12-12, issue #412) is an
organization built for a product: no file without a place, patterns used where they fit, the current
features of the installed framework.

Sources. "Expo" below is Expo's documentation for SDK 58 (https://docs.expo.dev, read on 2026-12-12 in
the `sdk-58` branch of expo/expo at 9dd2b2b), "React Native" that of 0.88 (https://reactnative.dev),
"React" https://react.dev. Where they prescribe nothing, the text says so and names its own source.

## Decision
1. **Navigation: Expo Router.** Routes are files of `src/app/`. Expo: "if you are building a new app,
   we recommend using Expo Router" (`/router/introduction/`); it is the recommended choice for Expo
   projects, with typed routes and deep links (`/develop/app-navigation/`). With two screens to move,
   the application is in practice a new one.
   - **Versions**: those the installed `expo` names in its `bundledNativeModules.json`, pinned:
     `expo-router` 58.0.34, `react-native-screens` 4.30.1, `expo-linking` 58.0.17. `expo-router`
     58.0.35 asks for another `expo-status-bar` than the installed one.
   - **Entry**: `expo-router/entry` is the `main` of `package.json` (`/router/installation/`). The root
     layout, `src/app/_layout.tsx`, replaces `App.tsx` (`/router/basics/core-concepts/`, rule 4).
   - **One root `Stack`**, without header, its content on the theme's background. The router provides
     the safe area's context itself, so the application mounts no `SafeAreaProvider`
     (`/develop/user-interface/safe-areas/`).
   - **No URL scheme**, a departure from the installation page, which adds one. The router starts
     without it: `expo-router` 58.0.34 catches the missing scheme and starts at `/`
     (`build/link/linking.js`, `getRootURL`; `tests/app/no-url-scheme.test.tsx`). The return from the
     sign-in is an https App Link, #322's to set (ADR-ARCH-059 decision 5), and a scheme any
     application can claim must not appear before that decision. A development build logs
     expo-linking's warning that no scheme is set.
   - **A link to no route changes nothing on screen**, as before: `src/app/+not-found.tsx`
     (`/router/error-handling/`) goes back to the screen the person was on, or to `/` when the link
     opened the application. A `<Redirect>` there would leave a second first screen under Android's
     Back. The router's own screen is in English and builds a URL from the missing scheme, which throws
     in a release build. The debugging route `/_sitemap` is off (`sitemap: false`,
     `/router/reference/sitemap/`; `tests/app/no-url-scheme.test.tsx` opens it).
   - **Typed routes** are on. They are in beta, as Expo states (`/router/reference/typed-routes/`): a
     failure of theirs can break the type check, never the application. The `typecheck` script
     generates them first with `expo customize tsconfig.json`, the page's command for a CI.
   - **No gesture or animation library yet.** `react-native-drawer-layout`, a dependency of the
     router, makes pnpm install `react-native-gesture-handler`, `react-native-reanimated` and
     `react-native-worklets` as peers, outside the versions SDK 58 names, and autolinking would put them
     in the build. `packageExtensions` in `pnpm-workspace.yaml` marks these peers optional. The change
     that first needs a drawer or a gesture installs them at the SDK's versions and removes the entry.

2. **Folders.** Expo prescribes that `src/app/` holds only routes and layouts, with everything else and
   the tests outside it (`/router/basics/core-concepts/`, rule 6; `/router/reference/testing/`), and
   documents the top-level `src/` (`/router/reference/src-directory/`). For the rest it gives folders by
   type as examples (`src/components`, `src/hooks`, `src/constants`) and prescribes none. Grouping by
   business process is this decision's, from the issue's direction and from the repository's
   documentary unit, the business process (root `CLAUDE.md`).

   | Place | Holds |
   |---|---|
   | `src/app/` | Routes and layouts only. `_layout.tsx` is the composition root: configuration, clients, theme mode |
   | `src/features/<name>/` | One folder per business process, named by its slug, or per screen that belongs to none (`home`, `configuration`): its screens, components, hooks, statuses and calls to the API |
   | `src/ui/` | Components, sizes and statuses several features share |
   | `src/theme/` | The theme read from `design/registry.json` (ADR-ARCH-063) |
   | `src/config/` | What the running application reads of its configuration, and the product's name |
   | `src/clients.ts` | The generated clients (ADR-ARCH-059 decision 11) and their context |
   | `config/` | The build configuration `app.config.ts` resolves; never in the bundle |
   | `tests/` | `tests/features/<name>/` and `tests/app/` mirror `src/`; at its root, the shared modules and the checks of the whole application |
   | `e2e/` | The screen checks on the web export |
   | `eslint/`, `scripts/`, the configuration files at the root | Tooling, never shipped |

   **Shared code that is none of these** (the session of #322, the local data of #364) gets its own
   folder, `src/<what it holds>/`, added by the issue that brings it, with its row in
   `eslint/boundaries.js`, that row's cases in `tests/import-boundaries.test.ts` and its line in
   `apps/mobile/CLAUDE.md`. Such a folder imports `src/config`, `src/clients.ts` and the generated
   packages; `src/app` and the features import it. Adding one applies this decision.

3. **Patterns.** The sources are the pages named; the rest is this decision's, so that a screen can be
   tested without the router and without the network.
   - A route is an adapter: it reads its parameters, takes the clients from their context and renders
     one screen of a feature. Every route can be opened by a link
     (`/router/basics/core-concepts/`, rule 2), so a parameter is untrusted input.
   - A screen receives its dependencies, and the navigation as callbacks, through its props.
   - The state and effects of a screen live in a hook of its feature (`use-service-status.ts`).
   - What the whole application needs is built once, in the root layout, and passed by a React context
     with a hook that throws outside it (`useClients`).
   - An invalid configuration replaces the navigator in the root layout: no link reaches a route
     without valid addresses.
   - A status one feature shows is defined in that feature, with the types and tones of
     `src/ui/status.ts`, which keeps the statuses every screen shows.

4. **Import boundaries.** Each place lists all it may import besides itself and npm packages. Anything
   else in the repository is refused.

   | From | May import |
   |---|---|
   | `src/app` | `src/features`, `src/theme`, `src/config`, `src/clients.ts` |
   | `src/features/<a>` | `src/ui`, `src/theme`, `src/config`, `src/clients.ts`, the two generated packages; never another feature |
   | `src/ui` | `src/theme` |
   | `src/theme` | `design/registry.json` |
   | `src/config` | nothing |
   | `src/clients.ts` | `src/config`, the two generated packages |
   | `app.config.ts` and `config/`, one place | `src/config/product.ts` |
   | `tests/`, `e2e/` | anything: they are not shipped, and no shipped file imports them |

   - `@saas-btp/api-client` and `@saas-btp/identity-client` are packages of this repository, not npm
     packages: only the rows that name them import them.
   - Among shipped files, only `src/app` imports `expo-router`.
   - Shipped code imports with `import`, `export ... from`, and `import()` of a plain string. Any other
     form is refused whatever it loads (`require`, `import()` of a template or an expression,
     `import x = require()`, the type `import("...")`), and so is a path that does not resolve: the check
     could not read their target.
   - A file of `src/` outside the places of decision 2, or a test in `src/`, is refused.

   The check is `eslint/boundaries.js`, part of the application's ESLint config, so the `lint` step of
   CI mobile fails on a break. It uses `import/no-restricted-paths` of `eslint-plugin-import`, which
   `eslint-config-expo` (`/guides/using-eslint/`) already carries; that rule passes over the imports it
   cannot read, hence the refusals above. `tests/import-boundaries.test.ts` breaks each boundary and
   shows it refused, and checks the shipped code with the comments that disable a rule ignored.

5. **Naming.** A component's file has the component's name in PascalCase; every other module is in
   kebab-case; a hook's file is `use-<name>.ts`; a route follows Expo Router's notation
   (`/router/basics/notation/`). An import that leaves its folder goes through the alias `@/*`, set to
   `src/*` (`/guides/typescript/`, `/router/reference/src-directory/`). The two cases are the ones the
   code already had; Expo prescribes neither.

6. **The platform's APIs the application relies on.** None is marked deprecated on its page, nor, for
   Expo's, in the API data of the documentation for SDK 58. Paths of https://docs.expo.dev,
   https://reactnative.dev and https://react.dev:

   | API | Used for | Source |
   |---|---|---|
   | `expo-router`: `Stack` with `headerShown` and `contentStyle` | The root stack | Expo `/versions/v58.0.0/sdk/router/stack/`, `/router/advanced/stack/` |
   | `expo-router`: `useFocusEffect`, `useRouter` and its `canGoBack`, `back` and `replace`; the type `Href` | A link to no route; the typed routes' test | Expo `/versions/v58.0.0/sdk/router/` |
   | `expo-router/testing-library`: `renderRouter` | The routes' tests | Expo `/router/reference/testing/` |
   | `react-native-screens`, `expo-linking` | Native modules of the router, never imported by the application | Expo `/versions/v58.0.0/sdk/screens/`, `/versions/v58.0.0/sdk/linking/` |
   | `expo-constants`: `Constants.expoConfig` | The configuration at run time | Expo `/versions/v58.0.0/sdk/constants/` |
   | `expo-status-bar`: `StatusBar` with `style` | The status bar's contrast | Expo `/versions/v58.0.0/sdk/status-bar/` |
   | `expo-system-ui` | `userInterfaceStyle` on Android | Expo `/versions/v58.0.0/sdk/system-ui/` |
   | `react-native-safe-area-context`: `SafeAreaView` | The safe area | Expo `/versions/v58.0.0/sdk/safe-area-context/` |
   | `@react-native-community/netinfo`: `useNetInfo` | The connection's state | Expo `/versions/v58.0.0/sdk/netinfo/` |
   | `react-native-svg` | The icons' drawing, through `lucide-react-native` | Expo `/versions/v58.0.0/sdk/svg/` |
   | `useColorScheme` | Light and dark | React Native `/docs/0.88/usecolorscheme` |
   | `StyleSheet`, `View`, `Text`, `ScrollView`, `Pressable` | The screens | React Native `/docs/0.88/stylesheet`, `/docs/0.88/view`, `/docs/0.88/text`, `/docs/0.88/scrollview`, `/docs/0.88/pressable` |
   | The global `fetch` | The generated clients | Expo `/versions/v58.0.0/sdk/expo/`: on Android it is `expo/fetch` |
   | `expo-dev-client` | The development build (ADR-ARCH-059 decision 2) | Expo `/versions/v58.0.0/sdk/dev-client/` |
   | `useState`, `useEffect`, `useRef`, `useCallback` | The state and effects of a screen | React `/reference/react/useState`, `/reference/react/useEffect`, `/reference/react/useRef`, `/reference/react/useCallback` |
   | `createContext`, `<SomeContext value>` as a provider, `useContext` | The contexts | React `/reference/react/createContext`, where `<SomeContext.Provider>` is the legacy way since React 19, and `/reference/react/useContext` |

## Consequences
- A development build made before this decision lacks `react-native-screens` and does not run the new
  code: a new one is needed.
- The Android bundle grows by the router (4.6 MB to 5.5 MB of exported bytecode).
- The next screen has one place, and a wrong import fails the lint with this decision's number.
- The check reads imports, not behaviour: that a route stays an adapter is for the review.

## Alternatives rejected
- **React Navigation, configured in code.** Expo names it as the other choice; the typed routes and the
  deep links Expo Router derives from the files would be written by hand.
- **Folders by type** (`components/`, `hooks/`), the examples of Expo's documentation. A change to one business process would
  touch every folder, and no boundary between processes could be checked.
- **`eslint-plugin-boundaries`.** A new dependency for what the installed plugin does.
- **A URL scheme now.** Nothing needs it to start, and the sign-in's return is #322's decision.
- **React Compiler.** A performance choice, independent of the organization.
