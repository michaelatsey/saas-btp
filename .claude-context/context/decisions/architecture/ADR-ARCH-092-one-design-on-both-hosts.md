# ADR-ARCH-092 — One approved design on both hosts, with its own fonts and sizes for the device in hand

Status: accepted
Date: 2026-12-28
Refs: issue #572; ADR-ARCH-057 decision 3; ADR-ARCH-063 decisions 1, 2, 4 and 8; ADR-ARCH-080 decision 1; ADR-ARCH-091
decisions 1 and 3; design/README.md; design/field-interface-rules.md.

## Context
A person signs in on two hosts: the web application's first page, the identity host's pages, then the first page again. The
look given to them by #530 and #558 followed the rules and was refused by the maintainer on 2026-12-28: columns stretched to
the window's edges, oversized buttons, no statement worth reading, the system font. The maintainer approved another design
the same day, in light and dark, drawn as a private mock-up. Issue #572 holds every value of it.

Four earlier choices stand in its way: no mock-up and no web font (ADR-ARCH-063 decisions 1, 2 and 8), controls drawn at 48px
on every device (decision 4), and a policy that names no source for a font (ADR-ARCH-091 decision 3).

## Decision
1. **One layout, written on each host and measured against the other.** The header, the statement beside the step from 64rem
   and the step alone below are the same on both hosts, in the same words. The web application writes them with Tailwind
   (`page-layout.tsx`), the identity host in `PageView` and `PageStylesheet`. A browser test opens both and compares where
   each shared part is, its size and its look. `design/README.md` states the layout.
2. **The product's own fonts, from each host's own origin.** DM Sans for the text and Instrument Sans for the headings: one
   variable file each, Latin characters, under the SIL Open Font License 1.1, whose text is kept beside the files. The
   registry still names the stacks, the system's fonts after these; each host declares the files, with `font-display: swap`,
   so a text is read while a font loads or when it never comes. No request leaves for a font provider. The files are
   written twice, and a test compares the copies. The field application keeps the system font until it is redrawn (#559),
   and its theme test names the stacks it replaces. This amends ADR-ARCH-063 decision 2.
3. **The identity host's pages gain `font-src 'self'`**, and nothing else changes in their policies; the operator console's
   is unchanged. `GET /fonts/dm-sans.woff2` and `GET /fonts/instrument-sans.woff2` are anonymous, unversioned, absent from the
   OpenAPI document and set no cookie: ADR-ARCH-057 decision 3's list gains them. A browser keeps them for a week without
   asking, unlike the stylesheet, since a font asked for again at each step of a sign-in would delay its text on a poor
   network. A font that changes therefore takes a new path. This extends ADR-ARCH-091 decisions 1 and 3 and ADR-ARCH-080
   decision 1.
4. **A control is drawn for the eye and answers for the finger.** A button and a field are drawn 36px high on both hosts.
   Where a finger is expected (a screen under 64rem wide, or a coarse pointer at any width), what answers is at least 48 by
   48 pixels and 8 pixels from any other, the area reaching beyond the drawing. With a fine pointer on a wide screen, the
   drawing is enough. The test measures what the browser answers at each point, not the box drawn. A field's text is 16px
   under 64rem, where a phone's browser zooms on a smaller one, and 14px above. A line of text has at most 75 characters.
   This amends ADR-ARCH-063 decision 4. The field application's sizes do not change.
5. **`brand` is dark enough in light to be read**, so it may draw the product's name and a bar of its mark. It is still never
   a status, a control's edge or a focus indicator. `primary` is the design's dark neutral in light and its light neutral in
   dark, no longer the gold.
6. **A mock-up may be where a design is chosen, never what is delivered from.** The maintainer may draw or have drawn a design
   to approve it. The issue then holds its values, and the registry, the rules and the code stay the only sources. There
   is still no Figma, and no mock-up in the repository. This amends ADR-ARCH-063 decisions 1 and 8.

## Consequences
- A change to the shared layout is made on both hosts, or the comparison fails.
- The web application's shadcn/ui buttons keep shadcn's own sizes; `touch:` in `button.tsx` and `dropdown-menu.tsx` gives them
  their area. A new control needs the same, which `targetSizes` checks at both widths.
- A sign-in loads about two font files more, once a week. A browser that refuses them shows the system's font.
- The account's actions are in one menu of the first page. While the menu is open the page behind takes no press, so the
  rules are measured on the menu alone.

## Alternatives considered
- **Fonts from a provider's servers.** Not retained: another origin in the policy of the sign-in pages, and each visitor's
  address given to a third party.
- **`next/font`.** Not retained: it renames the families, so the registry's names would no longer be those drawn, and it
  serves one host of the two.
- **A package of components shared by both hosts.** Not retained: one renders React, the other Razor. The test gives the
  guarantee without a second build in the identity host.
- **Controls drawn at 48px everywhere.** Refused with the former look: on a desktop they outweigh the text.
- **The coarse pointer alone as the sign of a finger.** Not retained: a narrow window is measured too, so that a phone that
  reports a fine pointer is still served.
