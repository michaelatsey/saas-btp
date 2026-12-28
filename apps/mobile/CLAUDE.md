# Field application - Expo (Android)

Conventions specific to `apps/mobile`. Repository-wide rules are in the root `CLAUDE.md`. The
application's surface is ADR-ARCH-059 (decisions 1, 2 and 11): Android only, Expo SDK 58 (React Native
0.88), Android 7 and later, a development build (expo-dev-client), never Expo Go. Its theme and field
interface rules are ADR-ARCH-063.

Run every command from the repository root.

## Every screen follows the field interface rules

Read `design/field-interface-rules.md` before writing or changing a screen, its section "The field
application" included (56px main actions, 18px body text, 24px icons, one primary action at the
bottom, the connection and synchronisation state always visible in words). Each rule names the check
that enforces it; the rules no tool checks are verified on the pull request's screenshots and on the
field device.

## Code organization

Decided by ADR-ARCH-069. Navigation is Expo Router: a route is a file of `src/app/`, under one root
stack. No URL scheme is set: the sign-in's return is an https App Link (ADR-ARCH-088).

| Place | Holds | May import, besides itself and npm packages |
|---|---|---|
| `src/app/` | Routes, layouts and `+native-intent.ts` only; `_layout.tsx` builds the session and the clients and provides the theme's mode | `src/features`, `src/session`, `src/theme`, `src/config`, `src/clients.ts` |
| `src/features/<name>/` | One folder per business process (its slug), or per screen that belongs to none: screens, components, hooks, statuses, calls to the API | `src/session`, `src/ui`, `src/theme`, `src/config`, `src/clients.ts`, the two client packages; never another feature |
| `src/session/` | The person's session: signing in, its return, the tokens and their refreshes, and its context (`useSession`) | `src/config`, `src/clients.ts`, the two client packages |
| `src/ui/` | Components, sizes and statuses several features share | `src/theme` |
| `src/theme/` | The theme | `design/registry.json` |
| `src/config/` | What the running application reads of its configuration; the product's name | nothing |
| `src/clients.ts` | The generated clients and their context (`useClients`) | `src/config`, the two client packages |
| `app.config.ts`, `config/` | The build configuration, never shipped | `src/config/product.ts` |
| `tests/`, `e2e/` | `tests/features/<name>/` and `tests/app/` mirror `src/`; shared modules and checks of the whole application at the root of `tests/` | anything |

- A route reads its parameters (untrusted: any link can open it), takes the clients from their context
  and renders one screen of a feature. Among shipped files, only `src/app/` imports `expo-router`.
- A screen receives its dependencies, and its navigation as callbacks, through its props; its state and
  effects live in a hook of its feature. A status only one feature shows is defined in that feature,
  with the types of `src/ui/status.ts`.
- A component's file is in PascalCase, any other module in kebab-case, a hook `use-<name>.ts`. An import
  that leaves its folder goes through `@/`.
- Import with `import`, `export ... from` or `import()` of a plain string: `lint` refuses any other form,
  a forbidden import, and a file without a place (`eslint/boundaries.js`;
  `tests/import-boundaries.test.ts` breaks each rule).
- Code several features share that has no place above (local data) gets its own folder of
  `src/`: its issue adds the folder, its row in `eslint/boundaries.js`, that row's test cases and its line
  here, as ADR-ARCH-069 decision 2 says.
- `typecheck` first writes the routes' types (`.expo/types/`, `expo-env.d.ts`, both ignored by git).

## Build and test

```bash
pnpm install --frozen-lockfile
bash scripts/ci/mobile-delivery-needed.test.sh
pnpm --filter @saas-btp/mobile run lint
pnpm --filter @saas-btp/mobile run typecheck
pnpm --filter @saas-btp/mobile run test
pnpm --filter @saas-btp/mobile run check:dev-config
pnpm --filter @saas-btp/mobile run export:android
pnpm --filter @saas-btp/mobile run export:web
pnpm --filter @saas-btp/mobile exec playwright install --with-deps chromium
pnpm --filter @saas-btp/mobile run test:screens
```

- These are the commands of `.github/workflows/ci-mobile.yml`. Keep the two in step.
- `test` runs the unit tests, `tests/**` (Jest, preset `jest-expo/android`, React Native Testing
  Library): the theme read from the registry item and its contrast, no theme value written by hand,
  the configuration per variant, the API status through the generated client, the screens, the session
  against a fake identity host (`tests/fake-identity-host.ts`), the sign-in's return through the real
  routes, the Android manifest Expo CLI generates (the App Link, the backup rules), the EAS build
  profiles' Node and pnpm in step with the root `package.json`.
- `check:dev-config` runs Expo CLI's own evaluation of `app.config.ts` with no dotenv file and no
  variable, as an EAS build of the development profile does.
- `export:android` bundles the application for Android (Metro resolves the client packages and
  `design/registry.json`); `export:web` builds the react-native-web export the screen tests serve,
  with `SCREEN_CHECK=1` and the test addresses. Metro keeps the configuration it embedded: after a change
  of an address or of `extra`, export once with `--clear`.
- `test:screens` runs `e2e/**` (Playwright, axe-core, and `apps/web/e2e/rules.ts`'s measurements) at
  390 by 844 in light and dark against `expo serve dist/web`, and writes a screenshot of each state to
  `test-results/screens/`: each service state online, then offline (Playwright's network emulation)
  and the connection not known yet (a browser that reports no `navigator.onLine`), then the sign-in
  screen at rest, offline and after a failure. A browser has no secure store, so nobody is signed in
  there. It proves the theme's values, the layout and the labels as the web renderer
  exposes them, not Android's drawing or accessibility tree: the field device's screenshots do.
- Chromium needs system libraries; without `sudo`, run the screen tests in Playwright's image, at the
  version of `@playwright/test`:

  ```bash
  docker run --rm -v "$PWD:$PWD" -w "$PWD/apps/mobile" -u "$(id -u):$(id -g)" -e HOME=/tmp \
    mcr.microsoft.com/playwright:v1.65.2-noble bash -c 'PATH=$PWD/node_modules/.bin:$PATH playwright test'
  ```

## Variants and configuration

`app.config.ts` passes `process.env` to `config/resolve.ts`, which Jest tests:

- `APP_VARIANT` unset or `development`: application ID `com.atseandco.rocelis.dev`. A missing
  `API_BASE_URL` or `IDENTITY_BASE_URL` takes the local defaults written there,
  `http://127.0.0.1:5080` and `http://127.0.0.1:5081`.
- `APP_VARIANT=staging`: application ID `com.atseandco.rocelis.staging`; `API_BASE_URL`,
  `IDENTITY_BASE_URL`, `WEB_BASE_URL` (https only) and `EAS_PROJECT_ID` are required, or the config
  throws.
- `WEB_BASE_URL` is the web application's origin, an https origin alone, without a port, on another
  hostname than the identity host's. The sign-in returns to `<WEB_BASE_URL>/field/sign-in/return`, the
  one address the build's intent filter opens (ADR-ARCH-088). The identity host's
  `Identity__FieldClient__RedirectUri` holds the same address. Unset in development, the build has no
  App Link and « Se connecter » says that this version cannot sign in.
- In every variant, an address with a user name, a password, a query string or a fragment throws,
  and no address error echoes the value: `extra` is public, embedded in the bundle.
- The base ID `com.atseandco.rocelis` is provisional until the first Google Play upload.
- No dotenv file is committed: the root `.gitignore` ignores them. No address is a secret.

## Development session

```bash
pnpm --filter @saas-btp/mobile start
```

- It serves the development build (`expo start --dev-client`), whose config at run time is the one
  this session serves (`Constants.expoConfig`).
- 127.0.0.1 on a device or an emulator is the device itself. Reach the machine's API with
  `adb reverse tcp:5080 tcp:5080` and `adb reverse tcp:5081 tcp:5081`, or set the machine's LAN
  address in the shell (`API_BASE_URL=http://<lan-ip>:5080 ...`) or in an `.env.development.local` of
  your own machine, which Expo loads in development mode and git ignores.
- The development build itself, through EAS: its profile uses the EAS environment `development`
  (eas.json). Set `EAS_PROJECT_ID` there once, as a plain-text variable, and give it in the shell too:
  EAS CLI 28.2.0 evaluates `app.config.ts` a first time before it reads that environment's variables
  (https://docs.expo.dev/eas/environment-variables/usage/), and without the ID it tries to write one into
  the config, which it cannot do in a dynamic one. With no address set there, the build takes the
  development defaults:

  ```bash
  EAS_PROJECT_ID=<id> pnpm --filter @saas-btp/mobile exec eas build --platform android --profile development
  ```

  or build it locally with `pnpm --filter @saas-btp/mobile run android` (Android SDK required).
  `android/` is generated, never committed.
- To sign in with a development build, build it with `WEB_BASE_URL` and an https `IDENTITY_BASE_URL`,
  staging's for example, whose `Identity__FieldClient__RedirectUri` is this build's return. The intent
  filter is in the build, so a change of `WEB_BASE_URL` needs a new one, and `start` is given the same
  two addresses. No `assetlinks.json` names the package `com.atseandco.rocelis.dev`, so approve its link
  by hand on the device (https://developer.android.com/tools/adb, `set-app-links`), and uninstall
  the staging build, which claims the same address:

  ```bash
  adb shell pm set-app-links --package com.atseandco.rocelis.dev 2 <web hostname>
  ```

## The session

`src/session/` is the one way to a person's tokens (ADR-ARCH-059 decision 5, ADR-ARCH-088).

- Tokens, the PKCE verifier and `state` are in `expo-secure-store` only (`records.ts`), never in a log, an
  error's message, a route's parameter or another store. Its config plugin keeps them out of Android's
  backups: never turn off its `configureAndroidBackup`.
- Everything that reads or changes them runs in the queue of `session.ts`: two refreshes never overlap,
  or the identity host ends the session. PowerSync's `fetchCredentials` goes through the same queue.
- Ask `accessToken("api" | "identity")` for a token at each request, and keep none. The identity host's
  client carries its own under `/api/v1/me/` (`src/clients.ts`), and sends none of these requests without
  a connection. Never send `scope=sync` on a refresh made here.
- Only `invalid_grant` ends the session. A fault of the network or of the host keeps it, and nothing is
  sent without a connection, nor by itself when the connection comes back.
- The calls to `/connect/token` are in `token-endpoint.ts`, outside the generated clients:
  `expo-auth-session` builds them, and they are sent with a limit that ends them.
- The sign-in's return is read by the session from React Native's `Linking`: the link received before it
  listens by `getInitialURL`, a later one by the `url` event. The first needs the generated activity to
  keep a new intent that carries a link (`config/keep-new-intent.ts`): without it, the return to an
  application Android ended is lost. The session handles every link it is given and drops none: the
  `state` decides. `src/app/+native-intent.ts` gives the router `/sign-in` in its place: never read a code
  or a `state` in a route.
- The sign-in's message is given to the screen reader by `use-announced-message.ts`
  (`src/features/access-platform/`): it is added to a live region already on the screen, one region per
  attempt, with a text that is never exactly the same twice. A region that appears with its text is not
  read out on Android.

## The theme

- `src/theme/theme.ts` imports `design/registry.json` and converts it: each `oklch()` colour into the
  sRGB gamut as hex (React Native draws no `oklch()`), the radius (held once, in the light block) from
  rem to dp. A change to a colour or to the radius reaches the application at its next build without
  editing it. The body and the headings are drawn in the platform's system font in
  place of the item's DM Sans and Instrument Sans, until the screens are redrawn (#559, ADR-ARCH-092
  decision 2): each font stack of the item is compared, family by family, with the one the application
  replaces (`MAPPED_FONTS`), so another font fails `tests/theme.test.ts`.
- Never write a colour or a radius in `apps/mobile`: draw `useTheme().colours.<key>` and
  `useTheme().radius`. `tests/no-hard-coded-theme-value.test.ts` fails otherwise. Sizes of the field
  rules live in `src/ui/field.ts`.
- A status uses `src/ui/status.ts`: a tone of rule 5 (`success`, `warning`), an icon and a French word.

## The client packages

- `@saas-btp/api-client` and `@saas-btp/identity-client` export TypeScript source with extensionless
  relative imports: Metro and Jest (babel-preset-expo) transpile and resolve them as the
  application's own files, with no extra configuration. Calls go through the generated clients on the
  platform's `fetch` (`src/clients.ts`): no HTTP library.

## Delivery

Each build profile of `eas.json` names the Node and pnpm the EAS build image installs with (the SDK 58
image's own Node is 22, below the repository's engines; https://docs.expo.dev/eas/json/);
`tests/eas-profiles.test.ts` keeps them in step with the root `package.json`.

`.github/workflows/deliver-mobile-staging.yml` starts an EAS build of the `staging` profile (an APK,
internal distribution) after a successful CI mobile run on a push to main that changed `apps/mobile/`,
a client package or `design/registry.json` (`scripts/ci/mobile-delivery-needed.sh`). Nothing else
spends a build of the Free plan's monthly quota.

- An app change whose CI mobile run on main failed is not delivered by a later run that skips: re-run
  that CI run once it passes. If the fix is a later commit outside those paths, the re-run still
  fails: run the staging build below from main, or deliver with the next change under those paths.
  A push whose range cannot be known skips and logs why; the same recovery applies.
- The staging build, the same script in the workflow and by hand (logged in to Expo):

  ```bash
  EAS_PROJECT_ID=<id> pnpm --filter @saas-btp/mobile run build:staging
  ```

  It runs `eas build` inside `eas env:exec preview`
  (https://docs.expo.dev/eas/environment-variables/usage/): EAS CLI evaluates `app.config.ts` a first
  time before it loads the EAS environment's variables, and the staging variant refuses to resolve
  without its addresses. `env:exec` evaluates the config before it has them too, so it runs in the
  development variant, and only the build in the staging one. The addresses come from EAS's `preview`
  environment alone: the script drops those of the shell, so one missing there stops the build.
  `tests/staging-build.test.ts` runs the script against a stand-in for `eas`.
- The maintainer's steps, once: create the Expo account and project, read its project ID; set
  `API_BASE_URL`, `IDENTITY_BASE_URL`, `WEB_BASE_URL` (plain text, https) and `EAS_PROJECT_ID` in EAS's `preview`
  environment; run the first staging build interactively from main, so that EAS creates the Android
  keystore. `--non-interactive` stays on `env:exec`, which otherwise pipes the build's output and
  leaves its questions without a terminal:

  ```bash
  EAS_PROJECT_ID=<id> pnpm --filter @saas-btp/mobile exec \
    env -u API_BASE_URL -u IDENTITY_BASE_URL -u WEB_BASE_URL APP_VARIANT=development \
    eas env:exec --non-interactive preview 'APP_VARIANT=staging eas build --platform android --profile staging'
  ```

  then create `EXPO_TOKEN` (Bitwarden first), and set it as the secret and `EAS_PROJECT_ID` as a
  variable of the `mobile-staging` GitHub Environment, restricted to main.
