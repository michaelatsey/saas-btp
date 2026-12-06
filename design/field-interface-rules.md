# Field interface rules

Every screen of the product follows these rules (ADR-ARCH-063). The field user works outdoors, in
sunlight, often with work gloves on, on a phone (root `CLAUDE.md`, Vision). A screen that breaks a
rule is not finished, whatever else it does.

Each rule names its source and what enforces it. "Checked" means a test fails the CI when the rule
is broken; "review" means no tool checks it, and the screenshots of the pull request are where the
maintainer verifies it.

## The rules

1. **Targets.** Every target (link, button, input, any control) is at least 48 by 48 CSS pixels, and
   at least 8 pixels from any other target.
   Source: Android's accessibility guidance, 48dp separated by 8dp
   (https://support.google.com/accessibility/android/answer/7101858); above WCAG 2.2 SC 2.5.5's
   44 by 44 (https://www.w3.org/WAI/WCAG22/Understanding/target-size-enhanced).
   Checked: `apps/web/e2e/rules.ts` `targetSizes`.

2. **Contrast, in light and dark.** Text at least 4.5:1 against what it is drawn on (WCAG 2.2
   SC 1.4.3). A control's boundary, a focus indicator and an icon at least 3:1 against the surface
   next to them (SC 1.4.11).
   Checked:
   - the theme's values, `apps/web/tests/theme/contrast.test.ts`: every `<name>` /
     `<name>-foreground` pair and `foreground` on `background` at 4.5:1; `muted-foreground` on
     `background`, `card`, `popover` and `muted` at 4.5:1; `border`, `input`, `ring`, `primary`,
     `destructive`, `success` and `warning` on `background`, `card` and `popover` at 3:1; a
     translucent value composed over its surface first;
   - the rendered page, `apps/web/e2e/first-page.spec.ts`: each control's boundary as rendered (its
     border, or its own background where that forms its edge) against the surface next to it, at
     rest and on hover; each target's focus indicator as drawn, reached by the keyboard; each status
     icon, the loading indicator and the primary action's icon while it works; axe-core's colour
     contrast, an undecided result counting as a failure;
   - `apps/web/tests/theme/component-alpha.test.ts`: no component draws a boundary or a focus
     indicator through an alpha (`ring-ring/50`), so what is measured is what is drawn.

3. **390 pixels wide.** Every screen fits 390 CSS pixels wide without horizontal scroll and without
   a clipped label.
   Checked: `apps/web/e2e/rules.ts` `horizontalOverflow` and `clippedText`, at a 390 by 844 viewport.

4. **Text size.** Text in an input is at least 16px (below it, mobile browsers zoom the page on
   focus); no text anywhere is below 14px.
   Checked: `apps/web/e2e/rules.ts` `textSizes`.

5. **A status is never colour alone.** A status is shown by its colour, an icon and a French word
   together. The icon and the word are drawn in `<status>-foreground` on `<status>` (`success`,
   `warning`, `destructive`), a pair rule 2 measures.
   Checked: the first page's test asserts the icon and the word of each status. Review: every new
   status of a new screen.

6. **One primary action per screen.** A screen offers one main thing to do, drawn as the primary
   button; anything else is secondary.
   Checked: the first page's test counts its buttons. Review: every new screen.

7. **French first, written for a site worker.** Labels are in French first (other languages later),
   in short sentences and everyday words: what happened, and what to do now. No technical term, no
   error code shown alone.
   Checked: the first page's `lang="fr"`. Review: the wording of every screen.

## The theme

Every colour, font and radius a screen uses comes from the theme, `design/registry.json`, through
the theme's tokens (`bg-primary`, `text-success-foreground`, ...): never a Tailwind palette colour
(`text-green-700`) or a literal colour value (`bg-[#fff]`).
Checked: `apps/web/tests/theme/no-hard-coded-colour.test.ts` (palette classes, hexadecimal and
functional colours, named colours, in classes, inline styles and the stylesheet outside the theme's
blocks), and the theme's single source, `apps/web/tests/theme/single-source.test.ts` (no variable,
font or colour outside the item's blocks, `@apply` included) with `scripts/ci/check-web-theme.sh`.

## For each pull request that changes a screen

- The CI's screen tests run it at 390px wide in light and dark, and keep a screenshot of each.
- The pull request shows those screenshots.
- The maintainer validates the screen on staging.
