# ADR-ARCH-088 — The field sign-in's return: one App Link on the web application's hostname, and a pending request that survives the application's end

Status: accepted
Date: 2026-12-26
Refs: issue #322, parent #255; #321 (the web application on staging); #425 (the staging build's variables); #542
(the values and the checks on the devices); BP-002 contract.md sections 3.1, 6, 7 and 8, BP002-AC-07.
Extends: ADR-ARCH-059 decision 5, which leaves the App Link's hostname to the field sign-in's sub-issue.
Supersedes: none.

## Context
The field application signs a person in on the identity host's pages, opened in Custom Tabs, and gets the code back
through one claimed `https` address, on a hostname other than the identity host's (ADR-ARCH-059 decision 5).

What the packages of Expo SDK 58 do on Android, read in their sources:
- `expo-web-browser` waits for the return in memory. When Android ends the application while the page is open, the
  return starts a new process, where nothing waits.
- `expo-router` waits 150 ms for the link that opened the application, then starts on the first screen.
- `expo-auth-session` compares a return's `state` with the request it is given, which can be one made again from
  values kept elsewhere. Its own `state` has 10 characters. Its calls to the token endpoint have no time limit,
  cannot be ended, and hide the answer's status.

## Decision
1. **The address** is `<WEB_BASE_URL>/field/sign-in/return`: on staging,
   `https://app-stg.rocelis.io/field/sign-in/return`.
   - The hostname is the web application's, which is not the identity host's and already serves over `https`.
   - The path belongs to the field application. The web application has no page there and adds none.
   - The intent filter holds that exact path (`android:path`), with `autoVerify`: every other page of the web
     application stays in the browser.
   - The identity host's `Identity:FieldClient:RedirectUri` holds the same address, character for character.
2. **`WEB_BASE_URL`** is a build setting of `apps/mobile`: an `https` origin alone, without a port, on another
   hostname than `IDENTITY_BASE_URL`.
   - A staging build requires it.
   - A development build may leave it out. It then has no App Link, and says that it cannot sign in.
   - A development build that sets it needs an `https` identity host. Its package is named by no `assetlinks.json`:
     the developer approves the link by hand on their device.
3. **`/.well-known/assetlinks.json`** is a Route Handler of `apps/web`. It names the staging package and the public
   fingerprint of its signing certificate. A new certificate or a production package changes this file, and the web
   application is deployed before the build that needs it.
4. **The pending request survives the application's end.** Its `state`, its PKCE verifier and its time are kept in
   `expo-secure-store` before the page opens.
   - It lasts one hour, as the web application's (`apps/web/src/server/bff/sign-in.ts`). The last five
     are kept, so that a page left open still completes after the person has started again. One that has expired is
     deleted at the application's next start, and all of them once the person is signed in.
   - A request serves one exchange: it is deleted before the code is sent, and the code is not sent when it cannot be.
   - A return with another `state` is refused and leaves it in place: any application can open the address, and must
     not be able to cancel a sign-in in progress.
   - A person who leaves the page is told the sign-in did not go through. The return that comes later still completes.
   - A digest of the last return handled is kept too: Android gives the link again to an application reopened from its
     recent tasks, and its outcome has been told already.
   - A return that arrives without a connection sends nothing, then or later. The person starts again once connected.
   - The requests and the tokens are kept with the identity host's address, and are never sent to another: a
     development build can be started with other addresses than those it signed in with.
5. **The return never reaches the router.** The session reads the link from the platform. `+native-intent` gives the
   router `/sign-in` in its place, so the code and `state` are in no route.
6. **A refresh whose answer is lost** is asked once more, within the identity host's 30 s of reuse (ADR-ARCH-044
   decision 3), each request ended at 10 s. When both are lost, or the application ends before the new tokens are
   written, the device holds a refresh token that may have served. It is sent at the next need, as the web application
   does.

## Consequences
- Where Android has not verified the link, the return opens in the browser, on the web application's not-found page.
  The code passes through that server and is of no use without the verifier. The person has to start again. #542
  checks the return on the field devices; if it fails there, ADR-ARCH-059 decision 5 asks for a new decision.
- The web application's hostname cannot change alone: the build, the identity host's setting and `assetlinks.json`
  change with it, and the builds already installed keep the former address.
- A verifier of an abandoned sign-in stays on the device until the application starts again after its hour, in the
  store that holds the tokens, excluded from the backups. It is of no use without a code, which lives 5 minutes.
- Decision 6 may end a session whose token had served. The device then has no copy of its successor, so the person
  signs in again in any case.

## Alternatives considered
- **A hostname of its own for the return.** Rejected: one more name, certificate and server for one file.
- **A path the web application uses, such as `/sign-in`.** Rejected: that page would open the application instead.
- **The pending request in memory only.** Rejected: Android ends applications in the background, on the older devices
  first, and the person goes to their messages or their e-mail for the code. The sign-in would be lost after the code
  was typed.
- **Never sending again, past the 30 s, a refresh token that may have served.** Rejected: the device cannot tell a
  request that never left from an answer that was lost. Everyone whose request was lost on a poor network would have
  to sign in again.
- **A private-use URL scheme for development builds.** Rejected: ADR-ARCH-059 decision 5 registers one `https`
  redirect address.

## References
Read on 2026-12-25 and 2026-12-26:
- Android: https://developer.android.com/training/app-links/verify-applinks, https://developer.android.com/tools/adb
  (`pm set-app-links`).
- Expo: https://docs.expo.dev/linking/android-app-links/, https://docs.expo.dev/router/advanced/native-intent/,
  https://docs.expo.dev/versions/latest/sdk/securestore/.
- Sources: `expo-web-browser` 58.1.0, `expo-auth-session` 58.0.20, `expo-secure-store` 58.0.4, `expo-router` 58.0.34.
