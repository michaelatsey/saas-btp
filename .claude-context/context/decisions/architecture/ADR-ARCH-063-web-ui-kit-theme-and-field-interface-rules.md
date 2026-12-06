# ADR-ARCH-063 — The web application's UI kit, its theme as one shadcn registry item, and the field interface rules checked in CI; no Figma

Status: accepted
Date: 2026-12-05
Refs: issue #314; parent #255 (BP-002); BP-002 `contract.md` §8; ADR-ARCH-059 decisions 1, 3, 11
and 13; ADR-ARCH-036; ADR-ORG-004.

## Context
ADR-ARCH-059 places the product's web application in `apps/web/`, Next.js on a Node.js server, and
leaves its scaffolding to a sub-issue (#314). How its screens are designed was decided by the
maintainer on 2026-11-29 and confirmed on 2026-12-05, without an ADR: shadcn/ui on Tailwind CSS; no
Figma and no hand-made design; the theme is one shadcn registry item in the repository; Claude Code
adds components through the shadcn MCP server; every screen follows one document of field interface
rules; a pull request shows its screens as screenshots; the maintainer validates screens on staging.
The brand (colours, fonts, logo, product name) is not decided: it belongs to the product's marketing
work, and until then the theme holds provisional values.

The field user works outdoors, in sunlight, often with work gloves on, on a phone (root `CLAUDE.md`,
Vision): target size, contrast and legibility are requirements of the domain, not of polish.

Until now `README.md` and `design/README.md` described `design/` as a Figma bridge, populated at the
AI OS's "Palier 3 — Figma in the loop" (`ai-os-roadmap.md`), and `ai-os-method.md` listed "Spec ->
Figma" and "Figma -> code" among the connections to build. Those are AI OS matters, which
`decisions-index.md` gives to `ADR-ORG`; they are recorded here rather than in a second ADR because
the issue asks for one ADR and because the decision that removes them is this one, about how the
product's screens are made.

## Decision
1. **UI kit.** The web application's screens are built from shadcn/ui components on Tailwind CSS,
   initialised by the shadcn CLI at its defaults (shadcn 4.24.1: style `base-nova` on Base UI, base
   colour `neutral`, icon library `lucide`, CSS variables). There is no design tool and no hand-made
   mock-up: a screen is designed in code, against the rules of decision 4.

2. **The theme is one registry item, its single hand-written source.** `design/registry.json` is a
   shadcn registry with one item, `saas-btp-theme`, of type `registry:theme`: shadcn/ui's
   documentation gives `registry:theme` for themes and `registry:style` for whole styles with their
   dependencies and components, and the item carries values only. The item holds every colour of
   `cssVars.light` and `cssVars.dark`, the radius, and the fonts in `cssVars.theme`, including the
   status pairs `success`, `warning` and `destructive`, each with its `-foreground`.
   - It is built by `shadcn build` and installed into `apps/web` by `shadcn add`, which writes its
     values into `apps/web/src/app/globals.css` (`theme:install`). The built JSON is not committed.
   - The stylesheet holds no value the item does not. The CI fails when `shadcn add` would change
     `apps/web` (`scripts/ci/check-web-theme.sh`), or when the stylesheet holds a value the item
     does not, which `shadcn add` would leave in place (`tests/theme/single-source.test.ts`).
   - Every value is provisional, and the item's `meta` says so: the list of provisional keys, the
     reason, and every value changed from what the CLI generated, with the reason for the change.
   - The fonts are system font stacks. A `registry:theme` item carries CSS variables and cannot load
     a web font. A web font loaded in the layout would be a second hand-written source. A
     `registry:font` item is a second item, and edits the layout. The CLI's own `--font-sans`
     resolved to nothing.
   - Screens use the theme's tokens, never a Tailwind palette colour or a literal colour value
     (`tests/theme/no-hard-coded-colour.test.ts`).

3. **Light and dark.** Both themes follow the device's setting through `next-themes`, as shadcn/ui's
   Next.js dark mode documents (class `dark` on `<html>`, system default).

4. **The field interface rules.** One document, `design/field-interface-rules.md`, states what every
   screen does:
   - targets of at least 48px, 8px apart;
   - text at 4.5:1, a control's boundary, a focus indicator and an icon at 3:1, in light and dark;
   - no horizontal scroll or clipped label at 390px wide;
   - text in inputs at 16px or more, nothing below 14px;
   - a status by its colour, an icon and a French word, never colour alone;
   - one primary action per screen;
   - French first, written for a site worker.

   Each rule names its source (Android's 48dp/8dp; WCAG 2.2 SC 1.4.3, 1.4.11, 2.5.5) and the check
   that enforces it, or "review" where no tool does. Components added later are brought to the rules
   (sizes at least 48px, boundaries and focus indicators drawn opaque).

5. **Their checks in CI**, `.github/workflows/ci-web.yml`, on every pull request touching
   `apps/web/`, `design/`, the packages or the workspace's manifests. The tools were chosen from the
   documentation of Next.js and of each tool:
   - **Vitest**, unit tests:
     - the item's colour pairs against the ratios, `border` and `input` included, with culori's WCAG
       contrast and translucent values composed over their surface;
     - the single source;
     - no hard-coded colour;
     - no boundary or focus indicator drawn through an alpha.
   - **Playwright with axe-core**, screen tests, on the built application served by `next start`, at
     390 by 844 in light and dark:
     - a screenshot of each screen, kept as the run's artefact;
     - axe-core with the WCAG 2.0 to 2.2 A and AA tags, where an undecided colour contrast fails the
       check;
     - the rules' measurements: targets, scroll and clipping, text sizes, each control's boundary as
       rendered at rest and on hover, focus indicators reached by the keyboard, and status icons;
     - a negative case for a boundary below 3:1;
     - every request the browser makes going to the web application's origin.

   A colour pair or a rendered boundary below the ratios fails the CI.

6. **The shadcn MCP server** is declared for Claude Code in the repository's `.mcp.json`:
   `pnpm --filter @saas-btp/web exec shadcn mcp`. This is shadcn/ui's documented entry with `pnpm`
   in place of `npx`, as the root `CLAUDE.md` requires, and with the `shadcn` pinned in `apps/web`
   in place of `@latest`, since dependencies are pinned exactly. `pnpm exec` runs it in `apps/web`,
   where `components.json` is. Claude Code adds components through it. The CLI was used directly only
   to scaffold the kit in #314, and by `theme:install`.

7. **The brand is left to the marketing work.** Colours, fonts, logo and product name are replaced
   in the item by a later issue once they are decided. The product name shown today is provisional.

8. **No Figma.** No design tool is part of how the product's screens are made. The AI OS roadmap's
   "Palier 3 — Figma in the loop" is replaced by this ADR, its text kept as history. So are the
   "Spec -> Figma" and "Figma -> code" connections of `ai-os-method.md`. `design/` now holds the
   theme and the rules (`design/README.md`).

9. **Next.js's agent files.** `next dev` would write an `AGENTS.md` into `apps/web` for its agent
   rules and its upgrade reminders. The repository's root `AGENTS.md` holds the reviewer's
   instructions (ADR-ORG-004 §1), so both are turned off in `next.config.ts` (`agentRules: false`,
   `experimental.agentUpgrade: false`). The Next.js guidance worth keeping is in
   `apps/web/CLAUDE.md`.

## Consequences
- A screen is reviewed on its screenshots and its checks, and validated on staging. There is no
  mock-up to compare it with.
- Changing the theme is one edit to `design/registry.json` followed by `theme:install`. Applying the
  brand is a change to that item only.
- The theme's generated values that broke the rules were changed and are listed in the item's
  `meta`:
  - `border`, `input`, `ring` and their sidebar forms were below 3:1;
  - `muted-foreground` on `muted` was below 4.5:1;
  - `destructive` under its foreground was below 4.5:1.

  shadcn's button sizes (24px to 36px) are raised to 48px and more. Its translucent focus rings and
  boundaries are drawn opaque.
- A component added through the MCP server arrives at shadcn's sizes and alphas. The unit and screen
  tests fail until it is brought to the rules.
- The screen tests need Chromium's system libraries: the CI installs them (`--with-deps`). Locally,
  without `sudo`, they run in Playwright's image (`apps/web/CLAUDE.md`).
- `shadcn add` contacts the shadcn registry, so the theme check needs network access.

## Alternatives considered
- **Figma as the design source, with exported tokens** (`design/` as a bridge, AI OS Palier 3):
  rejected by the maintainer's decision. It adds a second source of truth and a tool to the loop,
  with no designer to own it.
- **The theme hand-written in `globals.css`**: there would be no single source to install from or
  check against, and the brand would land as scattered edits.
- **`registry:style`** for the theme: documented for whole styles with dependencies and components.
  The theme carries values only.
- **A web font through `next/font` in the layout, or a `registry:font` item**: each adds a second
  hand-written source of the theme, the layout or a second item. Both remain open to the brand
  work, which may choose to add one.
- **Theme values in the stylesheet checked only by `shadcn add` and a diff**: `shadcn add` never
  removes a variable, so a value added by hand would pass. The single-source test closes that gap.
- **The shadcn MCP server through `npx shadcn@latest mcp`**, as documented: this uses npm, which the
  root `CLAUDE.md` forbids, and an unpinned version.

## References
- shadcn/ui: theming (https://ui.shadcn.com/docs/theming), registry
  (https://ui.shadcn.com/docs/registry/getting-started), item types and examples
  (https://ui.shadcn.com/docs/registry/registry-item-json,
  https://ui.shadcn.com/docs/registry/examples), MCP server (https://ui.shadcn.com/docs/mcp), CLI
  (https://ui.shadcn.com/docs/cli).
- Next.js 16.5.0's bundled guides (`node_modules/next/dist/docs/`): Vitest, Playwright,
  instrumentation, environment variables; `transpilePackages`
  (https://nextjs.org/docs/app/api-reference/config/next-config-js/transpilePackages); ESLint
  (https://nextjs.org/docs/app/api-reference/config/eslint).
- Playwright: accessibility testing with `@axe-core/playwright`, `webServer`, `colorScheme`
  (https://playwright.dev/docs/accessibility-testing).
- Android accessibility, touch targets (https://support.google.com/accessibility/android/answer/7101858);
  WCAG 2.2 SC 1.4.3, 1.4.11, 2.5.5 (https://www.w3.org/WAI/WCAG22/Understanding/target-size-enhanced).
