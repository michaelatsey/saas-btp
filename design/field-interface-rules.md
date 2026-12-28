# Field interface rules

Every screen of the product follows these rules (ADR-ARCH-063). The field user works outdoors, in
sunlight, often with work gloves on, on a phone (root `CLAUDE.md`, Vision). A screen that breaks a
rule is not finished, whatever else it does.

Each rule names its source and what enforces it. "Checked" means a test fails the CI when the rule
is broken; "review" means no tool checks it, and the screenshots of the pull request are where the
maintainer verifies it.

## The pages after signing in

On the web application's pages after signing in, shadcn/ui's sizes and WCAG 2.2 AA replace rule 1's 48px and 8px,
rule 2's 3:1 edge of every control and rule 4's 14px: a target is at least 24 by 24 CSS pixels (SC 2.5.8), and text keeps
rule 2's contrast (ADR-ARCH-093). An item of the account's menu shows the focus as shadcn/ui draws it, by `accent` behind
it and no ring; every other control keeps its focus indicator at 3:1. The other rules hold there. The sign-in pages and the field application keep
every rule.
Checked: `apps/web/e2e/rules.ts`, which tells these pages by their layout (`PRODUCT`).

## The rules

1. **Targets.** Where a finger is expected, on a screen under 64rem wide or with a coarse pointer at any
   width, what answers it is at least 48 by 48 CSS pixels for every target (link, button, input, any
   control), and at least 8 pixels from what answers for any other. The control itself is drawn 36px high:
   its area reaches beyond the drawing (ADR-ARCH-092 decision 4). With a fine pointer on a wide screen, a
   target is at least 24 by 24 (WCAG 2.2 SC 2.5.8).
   Source: Android's accessibility guidance, 48dp separated by 8dp
   (https://support.google.com/accessibility/android/answer/7101858); above WCAG 2.2 SC 2.5.5's
   44 by 44 (https://www.w3.org/WAI/WCAG22/Understanding/target-size-enhanced).
   Checked: `apps/web/e2e/rules.ts` `targetSizes`, which asks the browser what answers at each point around a
   control, at 390px and, with a coarse pointer, on a wide screen; `apps/web/e2e/rules.spec.ts` holds the cases
   it must refuse. While a modal menu is open, its items are measured, and not the page behind it, where any press
   closes the menu; a modal dialog's controls likewise. A control in a part that scrolls is measured against
   one outside it at every place that scrolling can give it.

2. **Contrast, in light and dark.** Text at least 4.5:1 against what it is drawn on (WCAG 2.2
   SC 1.4.3). A control's boundary, a focus indicator and an icon at least 3:1 against the surface
   next to them (SC 1.4.11).
   Checked:
   - the theme's values, `apps/web/tests/theme/contrast.test.ts`: every `<name>` /
     `<name>-foreground` pair and `foreground` on `background` at 4.5:1; `muted-foreground` on
     `background`, `card`, `popover` and `muted` at 4.5:1, and `link` and `brand` on the same four; `foreground`
     on `muted` at 4.5:1; each status (`success`, `warning`, `destructive`, `info`) and `foreground`
     on that status's `-subtle` surface at 4.5:1; `destructive` on `background` and `card` at 4.5:1, for an
     error under its field; `border`, `input`, `ring`, `primary` and each status
     on `background`, `card` and `popover` at 3:1; a translucent value composed over its surface
     first;
   - the rendered page, `apps/web/e2e/checks.ts`: each control's boundary as rendered (its
     border, or its own background where that forms its edge) against the surface next to it, at
     rest and on hover. Three are excepted, which have no edge and are told by their words: a menu's items
     (`menuitem`), its choices (`menuitemradio`) and the entries of the side menu (`sidebar-menu-button`), only
     while they are drawn without a border and with no fill but `accent` or `sidebar-accent`
     (`drawnWithoutEdge`; `rules.spec.ts` holds the cases still refused);
   - in the same file, each target's focus indicator as drawn, reached by the keyboard, and the gap
     that keeps it apart from the button's own fill, whose colour can be close to it; each status
     icon, the loading indicator and the primary action's icon while it works; axe-core's colour
     contrast, an undecided result counting as a failure;
   - `apps/web/tests/theme/component-alpha.test.ts`: no component draws a boundary or a focus
     indicator through an alpha (`ring-ring/50`), so what is measured is what is drawn.

3. **390 pixels wide.** Every screen fits 390 CSS pixels wide without horizontal scroll and without
   a clipped label.
   Checked: `apps/web/e2e/rules.ts` `horizontalOverflow` and `clippedText`, at a 390 by 844 viewport.

4. **Text size.** On a screen under 64rem wide, text in an input is at least 16px (below it, mobile
   browsers zoom the page on focus); no text anywhere is below 14px.
   Checked: `apps/web/e2e/rules.ts` `textSizes`.

5. **A status is never colour alone.** A status is shown by its colour, an icon and a French word
   together. The statuses are `success`, `warning`, `destructive` and `info`. The icon and the word
   are drawn in `<status>-foreground` on `<status>`, or, where a quieter surface is needed, in
   `<status>` on `<status>-subtle`; a longer text on that surface is in `foreground`. A neutral state
   (the web application's waiting and signed-out badges) is drawn in `foreground` on `muted`, with
   its icon and its word. Rule 2 measures every one of these pairs. `brand` never tells a status.
   Checked: the first page's test asserts the icon and the word of each status. Review: every new
   status of a new screen.

6. **One primary action per screen.** A screen offers one main thing to do, drawn as the primary
   button; anything else is secondary.
   Checked: the first page's tests (`apps/web/e2e/first-page.spec.ts`, `company.spec.ts`) name the
   primary button of each state, if any, and every other button, drawn as secondary. Review: every new
   screen.

7. **French first, written for a site worker.** Labels are in French first (other languages later),
   in short sentences and everyday words: what happened, and what to do now. No technical term, no
   error code shown alone.
   Checked: the first page's `lang="fr"`. Review: the wording of every screen.

8. **Lines of at most 75 characters**, so that the eye finds the next one.
   Checked: `apps/web/e2e/rules.ts` `lineLengths`, on the lines as the browser breaks them.

## The field application

`apps/mobile` (Android, React Native on Expo) follows the rules above, but draws its targets at their full
size, 48px and more, and adds what a phone used
outdoors with work gloves needs. Its sizes are named once, in `apps/mobile/src/ui/field.ts`.

1. **Main actions 56px high.** Above rule 1's 48: a gloved thumb on a site.
   Source: Android's 48dp minimum (rule 1), raised for gloves (#313).
   Checked: `apps/mobile/tests/features/home/HomeScreen.test.tsx` (its style) and
   `apps/mobile/e2e/first-screen.spec.ts` (the rendered height).
2. **Body text 18px.** Read outdoors, in sunlight: no text of the field application is smaller.
   Checked: the same two tests, on every text of the screen.
3. **Icons 24px.**
   Checked: the same two tests, on every status icon.
4. **One primary action, at the bottom, full width, inside the safe area.** Rule 6's one primary
   action, where the thumb reaches it.
   Checked: the same two tests (its position after the content, its width, its container at the
   bottom of the screen). Review: the safe area, on the field device's screenshots.
5. **The connection and synchronisation state always visible, in words, never blocking the work.**
   Each by its colour, an icon and a French word (rule 5), above the content, never a modal; the
   screen and its primary action stay usable offline.
   Checked: `apps/mobile/tests/features/home/HomeScreen.test.tsx` (every state, the content and the
   action enabled offline) and the screen test (online, offline and not known yet, each at 390px in
   light and dark, the action usable offline). Review: the wording.

In the field application, a state not known yet (the service or the account being read, the
connection not reported yet) is drawn in the `info` pair, with its own icon and word: `warning` is
kept for what the person must take care of.
Checked: `apps/mobile/tests/features/home/HomeScreen.test.tsx` and
`apps/mobile/tests/features/access-platform/AccountCard.test.tsx`.

The screen tests render the application with react-native-web, at 390px wide in light and dark, with
axe-core and the measurements of `apps/web/e2e/rules.ts`. They prove the theme's values, the layout
and the labels as the web renderer exposes them, not Android's own drawing or accessibility tree,
which the field device's screenshots in light and dark show.

## The colours and their use

The product is a serious, modern work tool. These rules hold for every screen of both applications.

1. **Restraint.** A screen carries no decorative pattern, no sun and no illustration. Its character
   comes from the colours, the type, the spacing and the clarity of the data.
   Review: the screenshots of the pull request.
2. **`brand` is the product's gold, and never a status.** It marks a few chosen places, never a large
   surface: the product's name above the statement and the third bar of the mark. It is readable as a text in
   light and in dark, but never an action, a control's boundary or a focus indicator, and never the only sign
   of a meaning; a text on it is in `brand-foreground`.
   Checked: `brand` on the surfaces, and `brand-foreground` on `brand`, by rule 2. Review: where it is used.
3. **`link` is the text of a link.** Inside other text it is also underlined, so that its colour is
   never the only sign. An action is a button, in `primary` or drawn as secondary.
   Checked: its ratio, by rule 2. Review: its use.
4. **`divider` is a decorative separator only**: a line between two parts of a screen, which can be
   removed without losing anything. It is below 3:1, so the edge of a control or of a field is
   `border` or `input`.
   Checked: each control's boundary as rendered, by rule 2. Review: every other line.
5. **`info` is something to know**, with nothing to repair or to take care of.
   Review: every new status.

## The theme

The fonts, their files and their licence: `design/README.md`. Every colour, font and radius a screen uses comes from the theme, `design/registry.json`, through
the theme's tokens (`bg-primary`, `text-success-foreground`, ...): never a Tailwind palette colour
(`text-green-700`) or a literal colour value (`bg-[#fff]`).
Checked: `apps/web/tests/theme/no-hard-coded-colour.test.ts` (palette classes, hexadecimal and
functional colours, named colours, in classes, inline styles and the stylesheet outside the theme's
blocks), and the theme's single source, `apps/web/tests/theme/single-source.test.ts` (no variable,
font or colour outside the item's blocks, `@apply` included) with `scripts/ci/check-web-theme.sh`.

The field application reads the item at build time (`apps/mobile/src/theme/theme.ts`): each
`oklch()` colour mapped into the sRGB gamut and written as hex, since React Native draws no `oklch()`
(https://reactnative.dev/docs/colors); the radius from rem to dp; the system font, for the font stacks
it maps family by family. No value is copied.
Checked: `apps/mobile/tests/theme.test.ts` (each value against the item, the converted pairs at the
ratios of rule 2, a font stack other than the mapped one failing) and
`apps/mobile/tests/no-hard-coded-theme-value.test.ts`.

## For each pull request that changes a screen

- The CI's screen tests run it at 390px wide and on a desktop, in light and dark, and keep a screenshot of
  each.
- The pull request shows those screenshots.
- The maintainer validates the screen on staging.
