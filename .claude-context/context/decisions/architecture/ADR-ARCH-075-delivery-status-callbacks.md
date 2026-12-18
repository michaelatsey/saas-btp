# ADR-ARCH-075 — The providers' delivery status callbacks: Twilio's verified with the primary Auth Token, Resend's with its webhook signing secret, every signed status recorded and none read

Status: accepted
Date: 2026-12-18
Refs: issue #265 and the maintainer's direction in it (https://github.com/michaelatsey/saas-btp/issues/265#issuecomment-7850766134);
parent #255; ADR-ARCH-034 decisions 1 and 2; ADR-ARCH-045 decisions 1, 2 and 4; ADR-ARCH-053 decisions 1 to 4;
ADR-ARCH-057 decisions 3, 5 and 9; ADR-ARCH-066; BP-002 contract.md §2, §3.4, §3.5 and §6.

## Context
ADR-ARCH-045 decision 2 records the delivery status callbacks "for the operator's investigation, not relied on",
and ADR-ARCH-057 decision 3 makes the providers' callbacks anonymous endpoints, "which each provider's signature
authenticates". Neither says which secret verifies each provider's signature, how a replay is told from a new
report, what a status row holds, or where the recording sits in ADR-ARCH-057 decision 5's lock order.

What the providers state, read on 2026-12-18:

- Twilio, https://www.twilio.com/docs/usage/security (dateModified 2026-10-14), "Validating requests": take the full
  URL "from the protocol (https...) through the end of the query string"; "sort all the POST parameters
  alphabetically (using Unix-style case-sensitive sorting order)"; "append the variable name and value (with no
  delimiters)"; "Sign the resulting string with HMAC-SHA1 using your AuthToken as the key"; "Base64-encode the
  resulting hash value"; "make sure you are using your primary AuthToken as the key". Its worked example (token
  `12345`, signature `L/OH5YylLD5NRKLltdqwSvS0BnU=`) is reproduced by the host's code in a test.
- Twilio, https://www.twilio.com/docs/usage/webhooks/webhooks-security (dateModified 2026-11-18): "By default, Twilio
  hashes the data with HMAC-SHA1, using your account auth token as the secret key"; with the Webhooks configuration
  API one can "instead sign with a shared key you manage"; "If the header is absent, your account auth token signed
  the request". The shared-key pages (https://www.twilio.com/docs/usage/webhooks/webhook-shared-keys and
  https://www.twilio.com/docs/usage/webhooks/webhook-configuration, dateModified 2026-11-18) state neither the
  input an HMAC_SHA256 shared key signs nor that Messaging status callbacks are covered; a request a shared key
  signs carries its signature in `X-Twilio-Signature` and the key in `X-Twilio-Webhooks-Signature-Settings`.
- Twilio, https://www.twilio.com/docs/messaging/guides/track-outbound-message-status (dateModified 2026-03-09): a
  status callback is asked "in the StatusCallback parameter of each message"; it is a POST
  `application/x-www-form-urlencoded` holding `MessageSid`, `MessageStatus` and `ErrorCode`; the answer "should have
  an HTTP status code of 200 (OK)"; no order is guaranteed. https://www.twilio.com/docs/messaging/guides/outbound-message-status-in-status-callbacks
  (dateModified 2026-07-21): no callback for the initial status, then sent or failed, then delivered or
  undelivered. The pages read state no retry of a callback answered with an error; by default a connection failure
  only is retried (https://www.twilio.com/docs/usage/webhooks/webhooks-connection-overrides, dateModified 2026-10-14:
  "rp", "Retry policy", default "ct", "retries on TCP connect or TLS handshake failure").
- Resend, https://resend.com/docs/dashboard/webhooks/verify-webhooks-requests: the headers `svix-id`,
  `svix-timestamp`, `svix-signature`; the raw body; a signing secret "specific to the endpoint". Svix,
  https://docs.svix.com/receiving/verifying-payloads/how-manual: HMAC-SHA256 over `{id}.{timestamp}.{body}`, keyed
  with "the base64 portion of your signing secret (this is the part after the `whsec_` prefix)", the header a
  space-delimited list of `v1,{base64}`, a constant-time comparison, and the timestamp compared "within your
  tolerance", no number stated. Its worked example is reproduced by the host's code in a test. Resend's event
  types (https://resend.com/docs/dashboard/webhooks/event-types) include the `email.` events of a message and others
  (`contact.`, `domain.`, ...); "Retries keep the same `svix-id` header"; a failed delivery is retried "Immediately; 5 seconds;
  5 minutes; 30 minutes; 2 hours; 5 hours; 10 hours; 10 hours", about 27 hours in all
  (https://resend.com/docs/dashboard/webhooks/retries-and-replays).

## Decision
0. **Status.** Accepted in the pull request of #265; the maintainer's review before the merge is the control
   (ADR-ORG-004 §4), as for ADR-ARCH-074 decision 0.
1. **Twilio's callbacks are verified with the account's primary Auth Token**, `Delivery__Twilio__AuthToken`, a
   secret the identity host uses for nothing else (it sends with its API key, ADR-ARCH-045), HMAC-SHA1 over the URL
   and the sorted parameters as the security page documents. The URL is the one the host gives Twilio in each
   message's `StatusCallback`, `Messages__IdentityOrigin` followed by `/delivery-statuses/sms`, with the query string
   as received: the host behind its proxy rebuilds it from its settings. The form's media type is compared, its
   parameters (a `charset`) ignored; a field given twice, a second signature header, or the shared-key header is
   refused.
2. **No shared key yet.** The pages read state neither the input a shared key signs nor that Messaging status
   callbacks are covered, so a verification of it could not be written as documented. The host moves to a shared
   key, and stops holding the Auth Token, by a new decision once Twilio documents both and #342's staging account
   makes it testable.
3. **Resend's callbacks are verified with the webhook's own signing secret**, `Delivery__Resend__WebhookSecret`,
   never with its API key: HMAC-SHA256 over `{svix-id}.{svix-timestamp}.` and the raw body, keyed with the decoded
   part after `whsec_`, against any `v1,` entry, in constant time. The timestamp must be within **5 minutes** of the
   host's clock, either way: Svix states none, and 5 minutes bounds a replay of a captured callback while allowing
   the clocks' drift.
4. **Both secrets are optional**, in every environment, and no part of their provider's group (ADR-ARCH-045's
   settings): unset, the endpoint refuses every callback (403), records nothing and logs a Warning naming the
   setting; the host still starts. Twilio's request carries `StatusCallback` only with the Auth Token and the
   `Messages` group set. A value set against its form refuses the start, naming the setting: any configured text
   for the Auth Token, whose form the pages read do not state; `whsec_` then base64 of at least one byte for the
   webhook secret, as Svix states it.
5. **The endpoints.** `POST /delivery-statuses/sms` and `POST /delivery-statuses/email`, by channel, so that no
   provider is named outside the Adapters (ADR-ARCH-045 decision 1): a Features slice whose endpoint hands the
   request, with no ASP.NET Core type, to a port the Adapters implement per provider, and records through a store
   port with no read method (ADR-ARCH-034 decision 1). Anonymous, unversioned, absent from the OpenAPI document
   (ADR-ARCH-057 decisions 3 and 9), answered with no body: 200 recorded, replayed, or a signed event that is no
   message's status; 400 signed but no status of the provider's form; 403 refused; 413 above 64 KB; 500 on a
   failure, which Resend retries and Twilio, by default, does not. Nothing of a callback is logged but its channel,
   its outcome and a failure's class.
6. **What is recorded.** `identity.delivery_statuses`: the channel, the provider's identifier of the message
   (Twilio's sid, Resend's `email_id`), the status as reported (Twilio's `MessageStatus`, Resend's event type),
   Twilio's `ErrorCode`, Resend's `svix-id` and `created_at`, and when the host received it; no recipient, sender,
   subject or body. Every signed status is recorded, a code's as well as a notice's (ADR-ARCH-045 decision 4
   reconsiders the pumping protection on them); a notice's are read through the identifier `identity.notice_sends`
   keeps, on (channel, identifier). No foreign key: a status may arrive before its send row commits, and a code's
   message has none. A replay is told from a new report as each provider allows: Resend's by its `svix-id` (two
   events of one type for one message are two rows); Twilio's, which carry no event identifier and report each
   status of a message once, by (identifier, status). The insert does nothing on either conflict.
7. **Lock order.** ADR-ARCH-057 decision 5 is extended: recording a status is one insert that does nothing on
   conflict, in a unit of work of its own that holds no other lock and awaits nothing after it but its commit; it
   waits at most on a concurrent insert of the same key, and no other unit of work touches the table.
8. **Nothing reads a status.** No code path reads one to decide an answer of BP-002; the architecture tests check
   it at IL level and in the module's SQL text. The operator console's reading is #288's (contract.md §3.4).

## Consequences
- The maintainer puts the primary Auth Token in the `saas-btp-identity` Doppler project and in Bitwarden with #342,
  and, after the merge, creates Resend's webhook on `<origin>/delivery-statuses/email` with the `email.` events, its
  signing secret in Doppler and Bitwarden. Until then each endpoint refuses every callback; staging starts as
  today.
- The identity host holds an account-wide Twilio credential, used only to verify. Promoting a secondary Auth Token
  in Twilio's Console makes every Twilio callback refused until the setting is updated and the host restarted;
  the statuses of that interval are lost, which nothing relies on.
- Twilio does not retry a callback the host answers 500, by default: such a status is lost. Resend retries.
- How long the statuses are kept is decided by no decision yet, as for the notices (ADR-ARCH-066).

## Alternatives considered
- **A Twilio shared key** (HMAC_SHA256, managed through the Webhooks configuration API with the API key): keeps the
  Auth Token out of the host, but its signed input and its coverage of Messaging callbacks are not documented on
  the pages read. Retained as the later move of decision 2.
- **A Messaging Service's status callback**: the host sends without a Messaging Service (ADR-ARCH-045 decision 2);
  per-message `StatusCallback` needs no change of route.
- **Recording only the statuses of a notice's message**: loses a status that arrives before its send row commits,
  and the codes' statuses ADR-ARCH-045 decision 4 names as evidence of pumping.
- **One uniqueness rule for both providers on (identifier, status)**: discards Resend's repeated events of one
  type, two clicks or two delays.
- **Endpoints in the Adapters, named by provider**: would map a route outside a Features slice, against
  ADR-ARCH-034 decision 1.
