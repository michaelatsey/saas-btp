# Web application - Next.js

Conventions specific to `apps/web`. Repository-wide rules are in the root `CLAUDE.md`. The
application's surface and its server are ADR-ARCH-059 (decisions 1, 3, 6, 11); its UI kit, theme and
field interface rules are ADR-ARCH-063.

Run every command from the repository root.

## Every screen follows the field interface rules

Read `design/field-interface-rules.md` before writing or changing a screen. Each rule names the
check that enforces it; the rules no tool checks are verified on the pull request's screenshots.

## Build and test

```bash
pnpm install --frozen-lockfile
pnpm --filter @saas-btp/web run lint
pnpm --filter @saas-btp/web run typecheck
pnpm --filter @saas-btp/web run test
scripts/ci/check-web-theme.sh
pnpm --filter @saas-btp/web run build
pnpm --filter @saas-btp/web exec playwright install --with-deps chromium
pnpm --filter @saas-btp/web run test:e2e
```

- These are the commands of `.github/workflows/ci-web.yml`. Keep the two in step.
- `typecheck` runs `next typegen` first: on a fresh checkout the route types do not exist yet.
- `test` runs the unit tests, `tests/**` (Vitest): the theme's contrast and single source, the
  hard-coded colours, and the server's configuration and clients.
- `test:e2e` runs the screen tests, `e2e/**` (Playwright), against the built application: run
  `build` first. It starts `next start` on port 3100 and a stub of the API and the identity host
  (`e2e/stub-api.mjs`) on port 4010, and writes a screenshot of each screen in light and dark to
  `test-results/screens/`.
- Chromium needs system libraries; `--with-deps` installs them with `sudo`. Without `sudo`, run the
  screen tests in Playwright's image, at the version of `@playwright/test`. The stub and `next start`
  run inside the container, so it needs no host network:

  ```bash
  docker run --rm -v "$PWD:$PWD" -w "$PWD/apps/web" -u "$(id -u):$(id -g)" -e HOME=/tmp \
    mcr.microsoft.com/playwright:v1.65.2-noble bash -c 'PATH=$PWD/node_modules/.bin:$PATH playwright test'
  ```

- `scripts/ci/check-web-theme.sh` compares `apps/web` with the git index: stage your changes first.

## Run

```bash
cp apps/web/.env.example apps/web/.env.local
pnpm --filter @saas-btp/web run dev
```

- The server reads `API_BASE_URL` and `IDENTITY_BASE_URL` (`src/server/config.ts`) where it runs:
  `.env.local` locally, the deployment's environment in staging and production. Neither is a secret.
  A server started without one logs the variable and answers every request with a 500.
- Never prefix a server variable with `NEXT_PUBLIC_`: Next.js would inline it into the browser's
  bundle.

## The server and the browser

- The browser calls the web application's server only, never the API or the identity host
  (ADR-ARCH-059 decision 3). The generated clients, `@saas-btp/api-client` and
  `@saas-btp/identity-client`, are imported from `src/server/` only: ESLint refuses them elsewhere,
  and `server-only` fails the build if a client component imports a module of `src/server/`.
- Turbopack transpiles the client packages' TypeScript source itself: no `transpilePackages`.

## The theme and the components

- The theme's values live in `design/registry.json` only. To change one, edit the item, then run
  `pnpm --filter @saas-btp/web run theme:install` and commit both; never edit the values in
  `src/app/globals.css` by hand (`design/README.md`).
- Use the theme's tokens (`bg-primary`, `text-success-foreground`, ...), never a Tailwind palette
  colour or a literal colour value.
- Add a shadcn/ui component through the shadcn MCP server (`.mcp.json`), not by hand. Then bring it to
  the rules: every size at least 48px (`h-12`, `size-12`) and no text below 14px (`text-sm`), and
  every boundary and focus indicator opaque (`ring-ring`, not `ring-ring/50`). The unit and screen
  tests fail otherwise. The shadcn CLI was used directly only to scaffold the kit, and by
  `theme:install`.

## Next.js

- Read the guide bundled with the installed version, `apps/web/node_modules/next/dist/docs/`,
  before writing Next.js code: this version may differ from what you know.
- `next.config.ts` keeps `cacheComponents` and `partialPrefetching` as create-next-app generates
  them: a component that reads request-time data (the API, cookies, headers) calls `connection()` or
  reads them inside `<Suspense>`, or the build fails; read the bundled guides on Cache Components
  before writing a page or a Route Handler.
- `next.config.ts` turns off `agentRules` and `experimental.agentUpgrade`, so `next dev` writes no
  `AGENTS.md` here: the repository's root `AGENTS.md` holds the reviewer's instructions
  (ADR-ORG-004 section 1).
