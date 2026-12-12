# ADR-ARCH-067 — An e-mail address over 254 code units as entered is refused as not usable, before any normalization

Status: accepted
Date: 2026-12-12
Amends: ADR-ARCH-052 decision 3
Refs: issue #414; #413 (#272), where it was found; ADR-ARCH-052 decisions 4 and 5; ADR-ARCH-035;
BP-002 contract.md section 3.1; INV-ACCESS-10.

## Context
ADR-ARCH-052 decision 3 records an e-mail address as entered and compares it on the form of ASP.NET
Core Identity's `UpperInvariantLookupNormalizer`. It sets no length, and expects the normalizer to
accept every text.

What the sources state, read on 2026-12-12:
- The normalizer of `Microsoft.Extensions.Identity.Core` 10.0.16 ([SRC-1], at the commit the package
  names) throws `InvalidOperationException` on a text longer than 256 UTF-16 code units that is not all
  ASCII, unless the switch
  `Microsoft.AspNetCore.Identity.InsecureAllowArbitraryLengthNormalization` is on. Its comment gives the
  reason, "to avoid the expensive work of normalization": it is the fix of GHSA-fq9x-gv3c-8fxr
  (CVE-2026-133289), "Costly Unicode normalization in ASP.NET Core Identity can be triggered with crafted
  input to consume excessive CPU and cause a denial of service". Up to 10.0.15 it accepts any length.
- RFC 5321 section 4.5.3.1.3: "The maximum total length of a reverse-path or forward-path is 256 octets
  (including the punctuation and element separators)". The address is the path without its `<` and `>`,
  so at most 254 octets, as RFC 3696's verified erratum 1690 says: "the upper limit on address lengths
  should normally be considered to be 254". RFC 6531, which allows an address in UTF-8, raises the length
  of the MAIL command line and states no other length for an address.

What the code did: MicroKit's `Email`, which the reading validates with, holds an address to 254 UTF-16
code units once composed (NFC). An address whose accents are entered decomposed (`e` then U+0301) could
therefore pass it with more than 256 code units as entered, and the normalizer then threw: the identity
host answered 500 to `POST /api/v1/sign-in/codes`, where contract.md section 3.1 has an address read or
answered 422. `Email` also composes the whole text before it measures it, the cost the advisory is about.

## Decision
1. **The bound.** An e-mail address longer than 254 UTF-16 code units as entered, the white space around
   it removed, is refused as not usable: TSK-1's error (ADR-ARCH-052 decision 1), answered as contract.md
   section 3 answers an input that is not a contact (422, "The contact must be a mobile phone number or an
   e-mail address."). Nothing else of ADR-ARCH-052 changes.
2. **Where.** The length is checked first, before any Unicode normalization, in the one test of a bare
   address that the reading uses (`BareAddress`), so it holds for every input of a contact (ADR-ARCH-052
   decision 4) and for an address read back from storage.
3. **What it guarantees.** No address makes the normalizer throw. The reading gives it two texts: the
   address as entered, held to 254 by decision 1, and its lower-cased composed form, held to 254 by
   `Email`. Both bounds are needed, since composing can lengthen a text (U+0958 becomes two code units).
   A change of `Email`'s bound must keep the second one within the normalizer's limit.
4. **What it does not guarantee.** The bound refuses only what is certainly over the standard's limit: a
   UTF-16 code unit is at least one octet of UTF-8, so more than 254 code units are more than 254 octets.
   An address with letters outside ASCII, at or under 254 code units, may still be over 254 octets, and a
   mail server may refuse it. Octets are not counted: the unit stays the one `Email` and the normalizer
   measure in, no address read today at or under 254 code units is newly refused, and proof of control
   remains the code (BP002-D1).
5. **The switch is never enabled.** It removes a security fix.

## Consequences
- The outcome no longer depends on the ASP.NET Core patch installed, nor on whether the text is ASCII.
- Raising the packages does not patch what a host runs on: the identity host takes the normalizer from the
  ASP.NET Core shared framework, in its image the one of the base image's digest (10.0.13 on this date),
  which moves by a bump of its own (ADR-ARCH-022 decision 6). The decision holds on either.
- An address over 254 code units as entered is refused even when its composed form is shorter. That
  composed form, if entered, is read. No mail server has to accept the entered form, which is the one
  recorded and sent to.
- An address over the bound recorded by an earlier reading would no longer be restored. None exists: the
  identity host is not deployed (#292).
- `identity.contacts.value` and `identity.notices.recipient_value` keep their 1016 characters, sized for
  254 composed code units entered decomposed, wider than what is now recorded. No migration.
- contract.md does not change: an address the standard does not allow is not an e-mail address the
  platform can use, which section 3.1's 422 already states.

## Alternatives considered
- **Composing the address before giving it to the normalizer.** Not retained: it reads addresses over the
  standard's limit as recorded, and still composes a text of any length unless a second bound is added.
- **Catching the normalizer's exception.** Not retained: an address would be read or refused according to
  the patch installed, and the costly composition in `Email` would stay.
- **A bound of 256, the normalizer's.** Not retained: it is the library's number for any name, not the
  limit of an address, and a library may change it.
- **Changing MicroKit's `Email`.** Not retained: it is a copied library (ADR-ARCH-035), and measuring the
  composed form is right for a value it stores composed.
- **A normalizer of our own, or the switch.** Not retained: the first duplicates what ADR-ARCH-052 chose to
  reuse, the second removes a security fix.

## References
Read on 2026-12-12:
- [SRC-1] `dotnet/dotnet` 70751fcf866e05a69b085a8d9e233b5da81aef80,
  `src/aspnetcore/src/Identity/Extensions.Core/src/UpperInvariantLookupNormalizer.cs`. The tag `v10.0.16`
  of `dotnet/aspnetcore` does not show the change.
- https://github.com/advisories/GHSA-fq9x-gv3c-8fxr.
- https://www.rfc-editor.org/rfc/rfc5321.html section 4.5.3.1.3; https://www.rfc-editor.org/errata/eid1690;
  https://www.rfc-editor.org/rfc/rfc6531.html.
