# Web application requirements

What every page of the web application (`apps/web`) must meet in security, speed, robustness and accessibility, and
how each point is proved. Where a decision already holds a rule, the line names it and says only what is added: read
the decision there.

## How it is used

1. **The issue** that changes a page names the rules that need care.
2. **The plan** answers them before the code.
3. **The pull request** holds a table "Web requirements": one line for each rule the change touches, with its evidence.
   It says which rule the change does not meet, and why.

| Rule | Met | Evidence |
|---|---|---|
| WEB-P2 | yes | `<route>` is `◐` in the build; with the read held back, `<test>` sees the title and the waiting state |

**Source.** A file name alone is a guide bundled with the installed Next.js (16.5.3), under
`apps/web/node_modules/next/dist/docs/app/guides/`; `getting-started/` and `api-reference/` are beside that folder.
"Project" marks what no guide says and the project decides. After an upgrade of Next.js, read the guides again.

**Proof.** Paths are under `apps/web/`, except those that begin with `design/`, `docs/`, `.github/` or `apps/`, from the
repository's root. Each test is named with what it shows, and shows nothing more.
"Review" means that no tool checks the rest: the evidence is in the pull request's table.

## Security

| No. | Rule | Source | Proof |
|---|---|---|---|
| WEB-S1 | Where a right is checked, and who decides it: ADR-ARCH-068 decision 2 and ADR-ARCH-070 decision 3. What is forwarded to the identity host also follows ADR-ARCH-086 decision 1 | Those decisions; `data-security.md`, `backend-for-frontend.md` ("Access to protected resources") | `tests/server/forward.test.ts`: without a session, 401 and nothing forwarded. `e2e/founding.spec.ts`: a closed page is refused by the proxy and by the page. `e2e/browser-address.spec.ts`: without the browser's address, nothing reaches the identity host. Review |
| WEB-S2 | Reads for a person: ADR-ARCH-070 decision 3 | That decision; `data-security.md` ("Data Access Layer") | `tests/architecture/`: `server-only` and the import boundaries. Review: the fields returned are those shown |
| WEB-S3 | State changes: ADR-ARCH-070 decision 4 and ADR-ARCH-064 decision 6. The sign-in's own navigations: ADR-ARCH-059 decision 6; the limit of its starts: ADR-ARCH-086 decision 2 | Those decisions. The guides use Server Functions, which the project refuses | `tests/server/csrf.test.ts`: the proxy. `tests/server/founding.test.ts`: the handler. `e2e/bff.spec.ts`: the built server. `e2e/sign-in-limit.spec.ts`: an address past its limit is refused |
| WEB-S4 | What comes from the browser is checked again on the server: form, size, time limit. An address may hold the identifier of a company, a workspace or a site (ADR-ARCH-098), never the name of any of them, nor the name or the identifier of a person. No name nor identifier of a person in a log or the browser's storage. ADR-ARCH-090 point 2 and ADR-ARCH-096 decision 3 say which digest a page may hold | `backend-for-frontend.md` ("Verify payloads"), `data-security.md` ("Validating client input"). Addresses, logs and storage: project | `tests/server/forward.test.ts`: the size. `tests/server/founding.test.ts`: the form, the size and the time of a founding. `e2e/founding.spec.ts`: storage and address. Review |
| WEB-S5 | No `dangerouslySetInnerHTML`. No `href` nor image source made from what a person typed. The browser loads no script, style, font or image from another origin. Whom it calls: ADR-ARCH-059 decision 3. Opening the identity host's sign-in pages is a navigation, not a call. What the BFF forwards to, and the server's direct calls to the token endpoint: ADR-ARCH-059 decision 6 | ADR-ARCH-059 decisions 3 and 6, ADR-ARCH-092 (fonts); the rest: project | `e2e/first-page.spec.ts`, `e2e/company.spec.ts`: the origins called. Review |
| WEB-S6 | The security headers and the content security policy hold on every answer. The header that keeps search engines away is ADR-ARCH-087 decision 6 | `content-security-policy.md`, `production-checklist.md` ("Security") for the policy; the other headers: project | `e2e/indexing.spec.ts`: the header of ADR-ARCH-087 alone, on pages, Route Handlers, refusals and unknown addresses. Review for the rest, until #621 brings its tests |
| WEB-S7 | A security release of Next.js, React or Node.js that concerns a version in use in production is there within 7 days, 2 days when it is exploited | Project | Review: the upgrade's pull request gives the date of the advisory and the deadline; once production has the version, its date and whether the deadline was met are added there |

## Speed

| No. | Rule | Source | Proof |
|---|---|---|---|
| WEB-P1 | Client Components: ADR-ARCH-070 decision 5. Everything else is a Server Component | That decision; `production-checklist.md`, `package-bundling.md` | Review |
| WEB-P2 | A page keeps its static part. Where a read goes: ADR-ARCH-070 decision 3; in addition, a layout awaits nothing above its children | `authentication-with-cache-components.md` (step 2), `instant-navigation.md`, `building.md`, `getting-started/fetching-data.md` ("With `loading.js`"); that a layout awaits nothing above its children: project | `next build` refuses a page without a static shell, as one that reads `cookies()` or `headers()` outside `<Suspense>`; it does not say that the shell is of use. Review: with the read held back, the static part is there and the waiting state is where the data comes. Model: `e2e/company.spec.ts`, "a slow service holds back neither the header nor signing out" |
| WEB-P3 | Reads that do not depend on each other start together. A read that several components need: ADR-ARCH-070 decision 3 | `production-checklist.md` ("Data fetching and caching"), `getting-started/fetching-data.md` | `tests/server/found-company.test.ts`: the companies are read together, a few at a time. Review: the shared read |
| WEB-P4 | The waiting state has the size of what comes: nothing moves when the data arrives | `streaming.md` ("CLS") | `e2e/tab-return.spec.ts`: nothing moves on coming back to a page. Review: a test, or a recorded observation, that goes from the first wait to the data shown and gives what moved. A screenshot of the wait alone is no proof |
| WEB-P5 | A cache and what is read for a person: ADR-ARCH-070 decision 3. A cache shared by a company is a decision of its own: the company in the key, the right checked before the cache is read | That decision, stricter than `authentication-with-cache-components.md` (step 4); the company's cache: project | `e2e/company.spec.ts`: no answer that holds a company's name may be stored, by its HTTP header; it says nothing of a cache on the server. Review: no `use cache` nor other store shared between requests holds what was read for a person; for a company's cache, a test of its key and of the right checked first |
| WEB-P6 | A menu press shows the next page at once: `<Link>` keeps its default prefetch, or the code says why not. A person's names still come only from a read made since they arrived (`src/components/fresh-names.tsx`) | `instant-navigation.md`, `optimizing-prefetching.md` | `e2e/menu.spec.ts`: the names. Review: the prefetch, until #664 brings its test |
| WEB-P7 | A list that can grow is paged by the API. Its search, filters and page are in the address, except what WEB-S4 keeps out of it. Three lists are not paged today, by contract: in `docs/business-processes/BP-001-found-company/contract.md`, section 2, `GET /api/v1/workspaces` and the `previousOrganizations` of `POST /api/v1/founding-references`; in `docs/business-processes/BP-006-create-site/contract.md`, section 2, `GET /api/v1/sites`. No other is excepted | Project | Review |
| WEB-P8 | An image goes through `next/image` with its size. A heavy part that few people open is loaded when it is opened | `production-checklist.md`, `api-reference/components/image.md`, `lazy-loading.md` | The lint warns of an `<img>` (`@next/next/no-img-element`). Review |
| WEB-P9 | The weights of the budget hold: for three pages, the scripts, styles and fonts under the ceilings of `e2e/page-weight-ceilings.json`, raised only by a change of that file. Targets for the times, at the 75th percentile, on phones and on desktops apart: LCP 2.5 s, INP 200 ms, CLS 0.1 | https://web.dev/articles/vitals (updated 2024-10-31); the budget: project | `e2e/page-weight.spec.ts`: `/sign-in`, the first page signed in and the founding page, each with an empty cache, at 390px, until the network is quiet; every font the page declares is counted, used or not; it says nothing of another page, of the HTML, nor of what an action loads. `node apps/web/scripts/measure.mjs` gives the same weights for a change. Review: the times, which nothing measures until #664 |

## Robustness

| No. | Rule | Source | Proof |
|---|---|---|---|
| WEB-R1 | Failures: ADR-ARCH-070 decision 6. In addition, `error.tsx` shows nothing of the error | `getting-started/error-handling.md`, `api-reference/file-conventions/error.md`, whose generic message covers the server's errors only; that nothing is shown: project | `tests/server/found-company.test.ts`: a failure is a value. `e2e/company.spec.ts`: it is told in French. Review: `error.tsx`, until #620 |
| WEB-R2 | Each page says its states before it is written: waiting, empty, read, refused, failed, session over, offline | Project | Review. Models: `e2e/company.spec.ts`, `e2e/founding.spec.ts` |
| WEB-R3 | A request has a time limit and is given up when the page is left; an answer that comes late changes nothing. An action on the account asked from the layout, as signing out, outlives the page: it has its limit, and the person is told what is not known | `backend-for-frontend.md` ("Verify payloads") for a limit on the server; the rest: project | `tests/features/founding-calls.test.ts`: the browser's limits. `tests/server/found-company.test.ts`: the limit of a read on the server. `e2e/founding.spec.ts`: a late answer changes nothing on the page the person went to; it proves neither a limit nor that the request was given up. Review: each new request's limit, and what ends it |
| WEB-R4 | Next.js preserves up to 3 routes, hidden in the document: a page with a draft or a name says what leaves with it, and stops its timers and listeners | `preserving-ui-state.md` for the "up to 3 routes" and what they keep; what leaves with a page: project | `e2e/founding.spec.ts`, `e2e/menu.spec.ts`: no name stays. Review: the timers and listeners |
| WEB-R5 | A page left open survives a deployment: it reloads instead of breaking, and what was typed is not lost without a word | `self-hosting.md` ("Version Skew"); the word before a loss: project | Review, until #625 brings its test |
| WEB-R6 | A change that waits for the network says so, and is safe to send twice | Project; for a founding, ADR-ARCH-090 point 4 | `e2e/founding.spec.ts`: the same request goes again when the person asks; the button is marked `aria-busy` while it waits, and the sign that turns on it is seen on the screenshot `founding-sending` only. `apps/api/src/modules/Access/tests/SaasBtp.Access.Adapters.IntegrationTests/FoundingReplayTests.cs`, `BP001_AC_13`: sent twice, it founds one company. Review: the same three points for each other change |

## Accessibility and words

| No. | Rule | Source | Proof |
|---|---|---|---|
| WEB-A1 | Every page follows `design/field-interface-rules.md`; for the pages after signing in, ADR-ARCH-093 decisions 1 to 4 say what changes and what stays | Both | `e2e/checks.ts` (axe-core) and `e2e/rules.ts`, called by each screen's test: the rules marked "Checked" there. Review: the screenshots for what is seen; for what they cannot show, the order of the focus, where it goes after an action and what the keyboard reaches, a test or what was observed. Model: `e2e/menu.spec.ts`, "the menu is announced, and works by the keyboard" |
| WEB-A2 | What is technical is in English, addresses included; what is shown is in French | Project | Review |

## What the application does not meet today

Each rule was compared with the code of `d0ca021`, on 2026-12-31. The change that closes a line removes it. A weakness
is never listed here: it is reported as `SECURITY.md` says.

| Rule | What is missing | Issue |
|---|---|---|
| WEB-S6 | `next.config.ts` sets `X-Robots-Tag` only: no policy, no security header | #621 |
| WEB-S7 | Nothing proposes the update of an npm package nor of the base image: `.github/dependabot.yml` covers the GitHub Actions only. No version is released yet (`SECURITY.md`), so no deadline applies so far | #131 |
| WEB-P2, WEB-P4 | The pages after signing in wait whole for the session, then for the companies (`account-page.tsx`, `company-home.tsx`), behind a badge smaller than what replaces it. The founding page has no static part, its gate having no fallback (`founding-gate.tsx`), then waits for the session and for its opening behind the same badge (`founding-account.tsx`, `founding-page.tsx`) | #657 |
| WEB-P6 | The links of the menus, the header and the founding page have `prefetch={false}`, without a reason | #664 |
| WEB-R1 | No `error.tsx`, `global-error.tsx` nor `not-found.tsx`: Next.js answers with its own page, in English | #620 |
| WEB-R3 | The request to sign in (`sign-in-button.tsx`) has its limit, but is not given up when its page is left: a late answer still opens the sign-in pages | #655 |
| WEB-R4 | A founding page left open is not told that another person signed in | #601 |
| WEB-R5 | No `deploymentId`, and the founding page does not say that what was typed goes with a reload | #625 |
| WEB-R6 | A founding without an answer goes again only when the person asks, against ADR-ARCH-090 point 4 | #602 |
| WEB-A2 | The addresses of the menu and of the founding page are in French | #619 |
