# design/

How the product's screens look, and the rules they follow (ADR-ARCH-063). Screens are built from
shadcn/ui components on Tailwind CSS; there is no design tool and no hand-made mock-up.

| Path | What it holds |
|------|---------------|
| `registry.json` | A shadcn registry with one item, `saas-btp-theme` (`registry:theme`): every colour, font and radius of the theme, in light and dark. It is the theme's only hand-written source. |
| `field-interface-rules.md` | The rules every screen follows, their sources, and the check that enforces each one. |

## The theme

- It is used by the web application (`apps/web`), the field application (`apps/mobile`) and the identity
  host's pages (`apps/api`), whose stylesheet, `PageStylesheet`, is a second written copy of the values,
  held to `registry.json` by a test: change it with `registry.json` (ADR-ARCH-091).
- The colours are the Rocelis brand's, in light and dark. The item's `meta` lists what is still
  provisional (the fonts, the radius, `chart-2` to `chart-5`), says why the colours differ from what
  the shadcn CLI generated, and records in `hex` the hexadecimal value of each colour, which its
  `oklch()` value must give back exactly (`apps/web/tests/theme/brand-values.test.ts`).
- A token is named for its use, not for the brand's own name of the colour: shadcn's `accent` is the
  surface behind a hovered item, and the brand's gold is `brand`. When to use `brand`, `link`,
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
  radius reaches it at its next build; a font change fails `apps/mobile/tests/theme.test.ts`, which
  also checks the converted pairs, until the application draws it.

## Components

Claude Code adds shadcn/ui components through the shadcn MCP server declared in the repository's
`.mcp.json`, then brings each one to the rules (target sizes, opaque boundaries and focus
indicators); `apps/web/CLAUDE.md` says how.
