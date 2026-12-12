# ADR-ARCH-070 — The web application's code organization: routes only in `src/app/`, one folder per business process in `src/features/`, server code in `src/server/` with a data access layer, and import boundaries ESLint enforces

Status: accepted
Date: 2026-12-12
Refs: issue #411; #323; ADR-ARCH-059; ADR-ARCH-063; ADR-ARCH-064; ADR-ARCH-068.

## Context
`apps/web` has one screen and its server (ADR-ARCH-059, ADR-ARCH-064). The screens of the business
processes come next, sign-in first (#323). Nothing said where their code goes, nor what may import
what beyond the generated clients, so each would have decided it again.

Sources. `docs:` is the guide bundled with the installed Next.js 16.5.0, under
`apps/web/node_modules/next/dist/docs/app/`; other sources are linked under References. Facts read or
observed on 2026-12-12:
- [DOC] Next.js is "unopinionated about how you organize and colocate your project files" and gives
  three strategies: files outside of `app`, files inside `app`, files split by feature or route; it
  asks to choose one and be consistent (`docs: getting-started/project-structure.md`).
- [DOC] It recommends a Data Access Layer for new projects: server only, performing the authorization
  checks, returning the minimum (`docs: guides/data-security.md`).
- [CODE] `src/proxy.ts` refuses every state-changing request without `X-CSRF: 1`, which Server
  Functions do not send (ADR-ARCH-064 decision 6).
- [CODE] `eslint-config-next` already registers eslint-plugin-import 2.32.0, whose
  `no-restricted-paths` resolves an import, the `@/` alias included, then compares folders. It follows
  a specifier written as a plain string only, and skips an import it cannot resolve.
- [CODE] The production install of `apps/web` (the `dependencies` stage of its Dockerfile) took 521 MB
  and 268 packages: `shadcn` and its dependencies, which only the build uses, and Playwright, which
  `next` declares as an optional peer and pnpm fills from the workspace.

## Decision
1. **Folders.** Next.js leaves the choice open; this combines two of its strategies, "Store project
   files outside of `app`" and the split by feature. A business process spans several routes, so its
   code cannot live in one route segment. The `src` folder is kept
   (`docs: api-reference/file-conventions/src-folder.md`).

   | Folder | Holds | Source, or the project's reason |
   |---|---|---|
   | `src/app/` | Routes only: the routing and metadata files Next.js names, and `globals.css`. A page or a layout composes features and shared components; it reads no data itself, `generateMetadata` excepted. A route group only for screens that share a layout the others do not have | `docs: getting-started/project-structure.md` ("Store project files outside of `app`", "Route groups") |
   | `src/features/<feature>/` | The components of one business process's screens, named by the slug of its `docs/business-processes/BP-XXX-<slug>/` folder, or of a part of the product no process owns (`service-status`). Flat, Server and Client Components side by side | Same guide, split by feature; the process is the project's documentary unit (root `CLAUDE.md`) |
   | `src/components/` | Interface shared by features, knowing none: `ui/` (shadcn/ui), `theme-provider.tsx`, and `hooks/` for a React hook several features share | shadcn/ui's `components.json` aliases (`ui`, `components`, `hooks`); `hooks` set to `@/components/hooks`, so that a component added through the MCP server (ADR-ARCH-063 decision 6) lands in a folder of this table |
   | `src/lib/` | Values and functions with no React, no server and no feature, usable on both sides | shadcn/ui's `lib` and `utils` aliases |
   | `src/server/` | Server-only code: configuration, generated clients, `bff/`, `session/`, `health.ts`, `data/` | `docs: getting-started/server-and-client-components.md` ("Preventing environment poisoning"); ADR-ARCH-059 decision 11 |
   | `src/server/data/<feature>.ts` | The data access layer (decision 3) | `docs: guides/data-security.md` ("Data Access Layer") |
   | `src/proxy.ts`, `src/instrumentation.ts` | Next.js's root files, beside `app` | `docs: api-reference/file-conventions/proxy.md`, `instrumentation.md` |
   | `tests/<area>/` | Unit tests, one folder per area of `src/`, and `architecture/`, `container/`, `theme/` and `support/`. A file is named after the module it tests, prefixed by its folder when the name alone is ambiguous (`session-store`) | `docs: guides/testing/vitest.md` leaves the place open; outside `src/`, a test is subject to no boundary and reaches no bundle |
   | `e2e/` | Screen and built-server tests, one spec per screen or server route, with their helpers. An `async` Server Component is tested here | `docs: guides/testing/vitest.md` (Vitest does not support them), `guides/testing/playwright.md` |

2. **Import boundaries.** An allow-list: a file of `src/` imports what its row names, and no other
   file of the repository, the tests, `e2e/` and the configuration files included. Packages installed
   from npm are free.

   | From | May import |
   |---|---|
   | `src/app/**`, `route.ts` excepted | `app` without its `route.ts` files, `features`, `components`, `lib`, `server/data` |
   | `src/app/**/route.ts` | `server`, `lib` |
   | `src/features/<feature>/**` | its own folder, `components`, `lib`, `server/data`; never another feature |
   | `src/components/**` | `components`, `lib` |
   | `src/lib/**` | `lib` |
   | `src/server/**` | `server`, `lib`, the generated clients |
   | `src/proxy.ts`, `src/instrumentation.ts` | `server`, `lib` |

   Next.js sets no boundary between folders, the server's excepted
   (`docs: getting-started/project-structure.md`, `server-and-client-components.md`). The project's
   reasons, row by row:
   - `src/app/` and `src/features/`: a screen reaches the server through the data access layer only, so
     a client, a session or a token is never one import away from a component
     (`docs: guides/data-security.md`). No file of `src/` imports a Route Handler, which is called over
     HTTP (`docs: api-reference/file-conventions/route.md`): it would reach the server past that layer.
   - Two features that need the same thing share it through `components`, `lib` or the data access
     layer, so one can change without the other.
   - `route.ts`, `src/proxy.ts` and `src/instrumentation.ts` answer a request or start the server, and
     render no interface (`docs: api-reference/file-conventions/route.md`, `proxy.md`,
     `instrumentation.md`).
   - `src/server/`: the server's rules do not depend on the screens that use them, so it imports none
     of the interface's folders. It alone imports the generated clients (ADR-ARCH-059 decision 11).
   - `src/components/` and `src/lib/` serve every feature, so they depend on none, and reading data is
     not theirs; `src/lib/` also runs on both sides, so it imports neither the server nor a component.

   The tests, `e2e/` and the configuration files import what they check, except the generated clients,
   by name or by path.

   A module specifier in `apps/web` is a plain string in an `import`, an `export ... from` or an
   `import()`. A template literal, a variable, `require`, `import x = require()` and the type form
   `import("...")` are refused: the check cannot follow them (eslint-plugin-import,
   `no-restricted-paths`; ESLint, `no-restricted-syntax`).

3. **Reads.** An `async` Server Component of the feature reads through `src/server/data/`, under
   `<Suspense>` with a fallback beside it (`docs: getting-started/fetching-data.md`, which recommends
   it, closer to the read than `loading.js`). A function of the data access layer:
   - runs on the server only, its module importing `server-only`;
   - calls the API or the identity host through the generated clients, and returns only what the
     screen shows: never a client, a session or a token (`docs: guides/data-security.md`);
   - when it reads for a person, reads the session itself on every call and trusts no check made in a
     layout, which does not render again on navigation (`docs: guides/authentication.md`, "Layouts and
     auth checks"), nor in `src/proxy.ts` (ADR-ARCH-068 decision 2). The API or the identity host
     decides the authorization; the function returns its refusal as a value. What a screen then does
     is #323's;
   - is not cached across requests when it reads for a person: caching such a read needs its own
     decision. A read several components of one request share is wrapped in React's `cache`
     (`docs: guides/authentication.md`; React, `cache`).

   Under Cache Components a read is kept out of the static shell by what it reads of the request,
   `cookies()`, or, when it reads nothing of it, by `connection()`: the read waits for a real request
   (`docs: api-reference/functions/connection.md`). That guide prefers `io()` to exclude a value from
   the static shell only, which is not this case: the API is not to be called without a visitor.

4. **State changes.** A Client Component of the feature calls the BFF's Route Handlers with
   `X-CSRF: 1` (ADR-ARCH-064 decision 6; `docs: guides/backend-for-frontend.md`), in a transition:
   `useTransition`, or a form whose `action` is a browser function, with `useActionState` (React). It
   then calls `router.refresh()` (`docs: api-reference/functions/use-router.md`). No Server Function
   and no `"use server"`, although Next.js's guides use them for mutations: the proxy refuses them, and
   ADR-ARCH-068 decision 2 rests on there being none.

5. **Client Components** start at the smallest interactive component and receive only the fields they
   use (`docs: getting-started/server-and-client-components.md`, "Reducing JS bundle size";
   `guides/data-security.md`).

6. **Errors.** An expected failure is a returned value, worded in French by the screen; an unexpected
   one is thrown to the segment's `error.tsx` (`docs: getting-started/error-handling.md`).

7. **Naming.** Next.js names its own files only and leaves the rest open
   (`docs: getting-started/project-structure.md`).
   - Files and folders in kebab-case, as shadcn/ui names those it adds (`components.json` page:
     `use-media-query`, `format-date`), so that one folder holds one form.
   - Components in PascalCase: React requires the capital (react.dev, "Your First Component").
     Functions and values in camelCase, hooks starting with `use` (react.dev, "Reusing Logic with
     Custom Hooks"), the form the generated clients have
     (`.claude-context/context/architecture/conventions/naming.md`).
   - One component per file, with those that exist only for it: react.dev ("Your First Component")
     keeps in one file components that are small or tightly related, and splits the others.
   - No `index` file that only re-exports, a server module's entry excepted
     (`server/session/index.ts`): `docs: guides/local-development.md` asks to import from the file.
   - `@/` from one area to another, Next.js's root files included (`docs:
     getting-started/installation.md`), a relative path within one (react.dev, "Importing and Exporting
     Components"). The guides impose neither; the project's reason: an import that leaves its area shows
     it, and a folder moves without its inner imports changing.
   - Routes typed by `PageProps`, `LayoutProps` and `RouteContext` (`docs:
     api-reference/file-conventions/page.md`, `layout.md`, `route.md`).

8. **APIs relied on**, each read in the installed version's guide or on react.dev, none deprecated:
   - the App Router's files, `proxy.ts`, `instrumentation.ts`, `connection()`, `useRouter` and awaited
     `params`, in the pages decisions 1, 3, 4 and 7 cite;
   - `cacheComponents` (`docs: api-reference/config/next-config-js/cacheComponents.md`) and
     `partialPrefetching` (`docs: api-reference/config/next-config-js/partialPrefetching.md`);
   - awaited `cookies()` (`docs: api-reference/functions/cookies.md`);
   - `generateMetadata` (`docs: api-reference/functions/generate-metadata.md`): only a page or a layout
     exports it, and what it returns may depend on external data. That is why it is the one place of
     `src/app/` that reads the data access layer (decision 1);
   - React's `<Suspense>`, `cache`, `useTransition`, `useActionState` and the form's `action`
     (References).

   Not used, because deprecated: `middleware.ts`, `preferredRegion`, `runtime = 'edge'`, `revalidateTag` with one
   argument, `params`, `searchParams` and `cookies()` read synchronously, and `themeColor`,
   `colorScheme` and `viewport` in `metadata`.

9. **The check.** `apps/web/import-boundaries.mjs` writes the table of decision 2 as ESLint blocks:
   `import/no-restricted-paths` for the folders and, outside `src/`, for the generated clients;
   `no-restricted-syntax` for the specifiers it cannot follow. The features are read from disk: a new
   folder has its boundary at once. CI's lint of the web application fails on an import that crosses
   one, and its type check on an import that does not resolve. No comment in a file silences a rule:
   `eslint.config.mjs` sets ESLint's `noInlineConfig` for every linted file of `apps/web`, the tests and
   the tooling included, so an exception to any rule is written there, for the files it names. Two unit
   tests hold the rest, in
   `tests/architecture/`:
   - `import-boundaries.test.ts` runs the application's ESLint configuration on an import that crosses
     each boundary, on ones that do not, on ones an inline comment tries to silence, and on every file
     the lint covers;
   - `code-organization.test.ts` fails on a file outside the table of decision 1, which would have no
     boundary, on a file of `src/app/` that is no route file, and on a module of `src/server/` without
     `server-only`, except the two whose header says why (`bff/csrf.ts`, `session/store.ts`).

10. **Dependencies.** `dependencies` holds what the code of `src/` imports and what `next start` runs;
    `devDependencies` what only the build's style sheet, the type check, the lint or the tests use.
    `next build` runs on both (pnpm, `install --prod`).
    - `shadcn` and `tw-animate-css`, imported by `globals.css` only, move to `devDependencies`.
    - The root `.pnpmfile.mjs` removes the optional peer `@playwright/test` from `next`: the
      application does not use Next.js's experimental test mode. An `overrides` entry cannot: pnpm
      11.9.0 leaves the peer's `peerDependenciesMeta`, and still fills it. pnpm records the file's
      checksum in the lockfile and refuses a frozen install without it, so the Dockerfile copies it
      and the root `.dockerignore` lets it in. It goes when `next` no longer declares that peer, or
      when pnpm can drop one by `overrides`.

## Consequences
- The production install takes 446 MB and 82 packages. ADR-ARCH-068's decisions stand; its
  Consequences' remark that `shadcn` and `playwright-core` are in the image no longer holds. Its
  720 MB are measured again on the image published from `main`.
- A new screen adds a folder in `src/features/`, a module in `src/server/data/` and a route. A new
  area, or a new edge between two, is a change to this decision, then to `import-boundaries.mjs` and
  its tests.
- A module specifier that cannot be a plain string, or a feature that needs another, has no way
  through: the shared part moves to `components`, `lib` or the data access layer.
- Known limit: `import.meta.glob` (`docs: api-reference/turbopack.md`) and `require.context` load
  modules by pattern or folder. Decision 2 allows neither form, but the check does not refuse them: the
  lint passes on both. Nothing in `apps/web` uses them. `next build` accepts both, and `server-only`
  fails it when one brings a marked module into a Client Component (tried on both). The rest is left to
  the review.
- The boundaries see imports, not behaviour: that a page reads no data outside `generateMetadata`,
  and that a data function returns the minimum, is left to the review.
- A change to `.pnpmfile.mjs` changes the lockfile, for the whole workspace.

## Alternatives considered
- Features inside `src/app/`, in private folders (`_components`): rejected; a process spans several
  routes, and a boundary between features would follow the URLs.
- Features split into `components/`, `hooks/`, `api/` folders from the start: rejected; one screen has
  three files. A feature that outgrows a flat folder is the reason to come back to it.
- Vertical slices holding their server code (`features/<feature>/server/`): rejected; the folders
  would no longer tell server code from the rest, and ADR-ARCH-059 decision 11's guard would depend on
  each feature.
- eslint-plugin-boundaries or dependency-cruiser: rejected; a new dependency for what the installed
  plugin does.
- `no-restricted-imports` alone: rejected; it compares the text of the specifier, so `../server/x`
  passes where `@/server/x` is refused, and it does not see `import()`.
- `lucide-react` (44 MB) and `@base-ui/react` (20 MB), bundled by `next build`, in `devDependencies`:
  rejected; `pnpm audit --prod` must show what ships to the browser, and a package Next.js leaves out
  of a bundle must not be missing from the container.

## References
- Next.js 16.5.0's bundled guides, cited above by path.
- React: https://react.dev/reference/react/cache, https://react.dev/reference/react/useTransition,
  https://react.dev/reference/react/useActionState,
  https://react.dev/reference/react-dom/components/form, https://react.dev/reference/react/Suspense,
  https://react.dev/learn/your-first-component,
  https://react.dev/learn/importing-and-exporting-components,
  https://react.dev/learn/reusing-logic-with-custom-hooks.
- eslint-plugin-import 2.32.0, `no-restricted-paths`:
  https://github.com/import-js/eslint-plugin-import/blob/v2.32.0/docs/rules/no-restricted-paths.md.
- ESLint, `no-restricted-syntax`: https://eslint.org/docs/latest/rules/no-restricted-syntax;
  `noInlineConfig`: https://eslint.org/docs/latest/use/configure/rules#disable-inline-comments.
- shadcn/ui, `components.json`: https://ui.shadcn.com/docs/components-json.
- pnpm: https://pnpm.io/pnpmfile, https://pnpm.io/cli/install.
