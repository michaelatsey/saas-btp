# design/

How the product's screens look, and the rules they follow (ADR-ARCH-063). Screens are built from
shadcn/ui components on Tailwind CSS, and the identity host's pages from Razor components. A design may be
approved on a mock-up, which stays out of the repository: the issue that delivers it holds its values, and
this directory and the code are then the only sources (ADR-ARCH-092 decision 6).

| Path | What it holds |
|------|---------------|
| `registry.json` | A shadcn registry with one item, `saas-btp-theme` (`registry:theme`): every colour, font and radius of the theme, in light and dark. It is the theme's only hand-written source. |
| `field-interface-rules.md` | The rules every screen follows, their sources, and the check that enforces each one. |

## The theme

- It is used by the web application (`apps/web`), the field application (`apps/mobile`) and the identity
  host's pages (`apps/api`), whose stylesheet, `PageStylesheet`, is a second written copy of the values,
  held to `registry.json` by a test: change it with `registry.json` (ADR-ARCH-091).
- The colours and the fonts are those of the design the maintainer approved on 2026-12-28 (#572), in light
  and dark. The item's `meta` lists what is still
  provisional (the monospace font, the radius, the chart colours), says why the colours differ from what
  the shadcn CLI generated, and records in `hex` the hexadecimal value of each colour, which its
  `oklch()` value must give back exactly (`apps/web/tests/theme/brand-values.test.ts`).
- A token is named for its use, not for the brand's own name of the colour: shadcn's `accent` is the
  surface behind a hovered item, and the product's gold is `brand`. When to use `brand`, `link`,
  `divider`, `info` and the `-subtle` surfaces: `field-interface-rules.md`, "The colours and their use".
- To change a value: edit `registry.json`, `meta.hex` included, then install it into the web
  application and commit both:

  ```bash
  pnpm --filter @saas-btp/web run theme:install
  ```

  `theme:install` builds the registry with `shadcn build` (into `apps/web/.registry/`, ignored by
  Git) and installs the item with `shadcn add`, which writes the values into
  `apps/web/src/app/globals.css`. Never edit the values in `globals.css` by hand: the CI fails when
  the stylesheet differs from what `shadcn add` installs (`scripts/ci/check-web-theme.sh`) or holds a
  value the item does not (`apps/web/tests/theme/single-source.test.ts`).
- The CI checks every colour pair of the item against the ratios of the rules, in light and dark
  (`apps/web/tests/theme/contrast.test.ts`).
- The field application, `apps/mobile`, needs no install step: it imports `registry.json` at build
  time and converts its values (`apps/mobile/src/theme/theme.ts`), so a change to a colour or to the
  radius reaches it at its next build. It draws the system font in place of the item's two fonts until its
  screens are redrawn (#559): `apps/mobile/tests/theme.test.ts` names the stacks it replaces, fails on any
  other, and checks the converted pairs.

## The fonts

DM Sans draws the text and Instrument Sans the headings. The item names them, before the system's fonts;
each host serves the files from its own origin (ADR-ARCH-092 decision 2).

| Font | Package and version | File | Licence |
|------|---------------------|------|---------|
| DM Sans | `@fontsource-variable/dm-sans` 6.0.0 | `dm-sans-latin-wght-normal.woff2`, kept as `dm-sans.woff2` | OFL-1.1 |
| Instrument Sans | `@fontsource-variable/instrument-sans` 6.0.0 | `instrument-sans-latin-wght-normal.woff2`, kept as `instrument-sans.woff2` | OFL-1.1 |

- The files are in `apps/web/src/components/fonts/` and in
  `apps/api/src/modules/Identity/SaasBtp.Identity.Features/PageAssets/Fonts/`, each with its licence's text.
  The two images hold the texts too: the web application's in `apps/web/licences/`, the identity host's beside its fonts.
  `apps/web/tests/theme/fonts.test.ts` and `PageFontsTests` hold the two copies.
- To replace a font, change both copies, and give the identity host's file a new path (`PageFonts`,
  `PageStylesheet`): a browser keeps the former one for a week.

## The layout of the sign-in pages

The pages a person crosses to sign in, and those of a person who has no company yet, have one layout on the web
application and the identity host, in the same words
(`apps/web/src/components/page-layout.tsx`; `PageView` and `PageStylesheet`).
`apps/web/e2e/hosts-alike.spec.ts` opens both, and compares each shared part's place, size and look.

- **Header**: 64px high, a `divider` line under it, the three-bar mark (the third bar in `brand`) and the
  product's name in the heading font, aligned with the content.
- **Content**: a box of 1024px at most, centred, its side margins included: 40px from 64rem, so 944px of
  content at most, and 20px below. The header's content follows the same box.
- **From 64rem**: the statement, then the step, 384px wide, 64px apart, a `divider` line on the statement's
  right edge; the step is centred in height. **Below 64rem**: the step alone, at the top.
- **Type**: the page's title 32px, 28px below 64rem, semibold, spaced -0.02em; the statement's 34px, -0.025em.
- **The step**: a short word above the title that says where the person is; the primary button as wide as the
  step, ending with an arrow; a secondary one on `card` with an `input` edge; an error under its field, with
  its icon, its word and a `destructive` edge. On arrival the focus is on the field, or on the title.

## The layout of the pages after signing in

A person who has a company works in the layout of shadcn/ui's `dashboard-01`, used as it ships with our theme, words and
mark (ADR-ARCH-093): `apps/web/src/components/app-sidebar.tsx`, `site-header.tsx` and `ui/sidebar.tsx`. Its sizes are
shadcn's and are written in no other place.

- **The menu** (`Sidebar`, `icon`, `inset`): at the top the mark and « Rocelis », alone on their line, as the first line of
  `dashboard-01`; under it the company's place; the groups; « Votre compte » last. « Sécurité » unfolds as in `sidebar-07`. On a
  phone the menu is a sheet.
- **The company's place** is the team switcher of `sidebar-07`: the company's initials in the square, its name, and a menu that
  holds « Mes entreprises » and no name. Without one company to name (several, none read), it says « Mes entreprises » and the
  square has that entry's icon. While the name of one company is read again, on a change of page or a return to the tab, its
  place is kept empty and the initials give way to the icon. The menu's item has a focus ring.
- **What concerns the company** is in « Organisation »: « Informations », « Membres et équipes », « Rôles », « Réglages ». **What
  concerns the person** is in « Votre compte »: « Mon profil », « Compte et sécurité », « Préférences », then the appearance and
  the session's two actions.
- **The menu folded** shows the mark, the company's initials, the entries' icons and the account's icon, each but the mark with its
  tooltip; the one of the initials is « Mes entreprises ». « Sécurité » is shown as
  current for the pages under it, and a press on it opens the menu and unfolds it.
- **The colours of the menu**: `sidebar` has the value of `muted` in light and of `card` in dark, so that the page stands out from
  the menu; `sidebar-accent`, behind the current entry, has the value of `border`.
- **The site header**: the button that folds the menu, or opens it on a phone, then the page's title. On « Vue d'ensemble » only,
  « Nouveau chantier » is on the right; under 23rem its icon alone, with the same accessible name.
- **A page**: one sentence that says what it is for, then its content. What the account's actions answered, and the
  service's state when something is wrong, are above it.
- **A page not ready** says so: « En préparation » in the `info` pair, then two to four lines, between `divider`
  lines, that name what the person will do there. It shows no figure, no name and no button.

## Components

Claude Code adds shadcn/ui components through the shadcn MCP server declared in the repository's
`.mcp.json`, then brings each one to the rules (target sizes, opaque boundaries and focus
indicators); `apps/web/CLAUDE.md` says how.
