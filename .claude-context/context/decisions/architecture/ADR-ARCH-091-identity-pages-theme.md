# ADR-ARCH-091 — The identity host serves its pages' stylesheet itself, a copy of the product's theme held by a test

Status: accepted
Date: 2026-12-27
Refs: issue #530; ADR-ARCH-057 decisions 3 and 9; ADR-ARCH-059 decision 4; ADR-ARCH-063 decisions 2 and 4; ADR-ARCH-071
decision 5; ADR-ARCH-074 decision 7; ADR-ARCH-080 decision 1; design/field-interface-rules.md.

## Context
The sign-in, check, stop and assisted recovery pages are the first screens a person sees, and they were served with no
style. They are Razor components rendered as static HTML by the identity host (ADR-ARCH-071), on another origin than the
web application. The content security policy of the stop and assisted recovery pages forbids any style; that of the sign-in
and check pages names no source for one.

The theme's values have one hand-written source, `design/registry.json`, which only the web application installs
(ADR-ARCH-063 decision 2). The field interface rules are measured in a browser by the web application's suite; the .NET
suite has no browser, and the pull request gate runs both suites already.

## Decision
1. **One stylesheet, from the host's own origin.** The four pages link `GET /pages.css`, a constant of the Identity module,
   and `GET /favicon.ico`, an SVG of the letter R. Both are anonymous, unversioned, absent from the OpenAPI document and set
   no cookie: ADR-ARCH-057 decision 3's list gains them. They answer with an entity tag and `no-cache`, so that a browser
   asks again and a new version is seen at once. No page holds a `style` element or a `style` attribute. This extends
   ADR-ARCH-071 decision 5 for these pages.
2. **A second written copy of the theme, held by a test.** The stylesheet writes the theme's values once, as variables: the
   light ones by default, the dark ones under `prefers-color-scheme: dark`. A test compares each block with
   `design/registry.json` in both directions, names what differs, and refuses a literal colour in any other rule. The icon's
   two colours are the item's `meta.hex` values, held the same way. This amends ADR-ARCH-063 decision 2, whose source stays
   the only place where a value is chosen.
3. **The policy of these pages gains `style-src 'self'` and `img-src 'self'`**, and nothing else changes in it. For the stop
   page this amends ADR-ARCH-080 decision 1: its HTML carries the two directives, while its script and its posts keep the
   headers of ADR-ARCH-074 decision 7. That decision is unchanged for the operator console, whose pages stay as they are.
4. **A message's status is read from its text alone.** Features maps each text of the pages to neutral, success, warning or
   destructive, drawn by a colour, an icon and, for the last two, the word « Attention » or « Erreur ». The answer to a
   contact therefore still says nothing more than its text (BP002-R2). The stop page's script holds the same map by outcome,
   and a test compares the two.
5. **The rules are measured on what the host serves.** A .NET test renders the states that it lists, with fixed values:
   they cover every page, every status and every set of buttons, not every text. It compares them, with the stylesheet, the
   stop page's script and each page's policy, with the files of `apps/web/e2e/identity-pages/`; `UPDATE_IDENTITY_PAGES=1` writes them again. The web application's Playwright suite opens
   those files under those policies, in light and dark, on a phone and on a desktop, and applies the field interface rules
   and axe-core. Cloudflare's widget is replaced there by an empty box of its size.

## Consequences
- Changing a value of the theme now takes two edits, the registry and the stylesheet; the build fails until both agree.
- Changing a page takes the files to be written again and committed; the diff shows what the browser receives.
- The real widget is not in the suites: what it draws is Cloudflare's. A change of these pages' policy needs a look at it.
- A page of this host with a stylesheet of its own needs no new route: it links the same one.

## Alternatives considered
- **The stylesheet generated from the registry at build time.** Not retained: a generator and a build step for some thirty
  values, where a test gives the same guarantee.
- **The web application's stylesheet, linked from its origin.** Not retained: another origin in the policy of the sign-in
  pages, and a sign-in that depends on the web application being up.
- **A browser in the .NET tests.** Not retained: a new dependency and a second browser set-up, where the web suite has both.
- **An inline style allowed by a hash or a nonce.** Not retained: `'self'` alone is simpler to read and to keep.
