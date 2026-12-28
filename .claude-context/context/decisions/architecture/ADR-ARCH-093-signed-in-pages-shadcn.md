# ADR-ARCH-093 — The pages after signing in follow shadcn/ui's sizes and WCAG 2.2 AA

Status: accepted
Date: 2026-12-28
Refs: issue #574; ADR-ARCH-063 decision 4; ADR-ARCH-092 decisions 4 and 5; design/field-interface-rules.md; design/README.md.

## Context
The pages after signing in are office pages: a menu, lists, settings. The first layout drawn for them (#574) took the rules of
the sign-in pages: controls answering over 48px, 8px apart, no text below 14px, an edge at 3:1 on every control. It meant
writing our own side menu and phone menu where shadcn/ui has both. The maintainer decided on 2026-12-28 that these
pages use shadcn/ui's `dashboard-01` and its components as they ship, with our colours, fonts and words only.

## Decision
1. **The components are shadcn/ui's, as they ship**: structure, sizes, spacing, radius, transitions, the sheet on a phone,
   folding, its cookie `sidebar_state` and its shortcut. The menu folds to its icons (`collapsible="icon"`), with the company's
   place and « Sécurité » as in `sidebar-07`. What we change is the theme, the French words and the mark. A file
   of `ui/` changed for another reason says why on the pull request.
2. **These pages meet WCAG 2.2 AA**, and not the stricter rules of the other pages: a target is at least 24 by 24 CSS pixels at
   every width and with any pointer (SC 2.5.8), and text has its contrast (SC 1.4.3). The least text size, the 48px area, the
   8px distance and the edge at 3:1 of every control do not apply to them. An item of the account's menu shows the focus as
   shadcn/ui draws it, by its background (`accent`) and no ring; every other control keeps its ring at 3:1.
3. **`border` and `sidebar-border` are quiet lines**, with the value of `divider`, as shadcn/ui uses them. `input` keeps 3:1 and
   draws the edge of a control on the pages of decision 4. **`sidebar` is not `background`**, so that the page stands out from the
   menu as in `dashboard-01`: it has the value of `muted` in light and of `card` in dark, and `sidebar-accent` that of `border`.
4. **Nothing else changes.** The sign-in pages, on both hosts, and the field application keep every rule. A signed-out page
   of the web application is measured by those, whatever component it uses.

This amends ADR-ARCH-063 decision 4 and ADR-ARCH-092 decision 4, for the pages after signing in only.

## Consequences
- `e2e/rules.ts` tells these pages by their layout (`PRODUCT`), and loosens nothing without it.
- On a phone, a target of these pages is smaller than on the sign-in pages. A page made for a gloved hand on a site belongs
  to the field application.
- An update of a component is taken with shadcn's own command and compared with the few differences.

## Alternatives considered
- **Our own menu at the sizes of the field rules.** Refused by the maintainer: it writes again what shadcn/ui has.
- **The new sizes on every page.** Not retained: a person signs in on a phone, on a site.
