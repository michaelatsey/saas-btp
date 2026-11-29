# ADR-ARCH-060 — The identity host registers its ES256 signing certificates as ECDSA keys and orders them itself

Status: accepted
Date: 2026-11-29
Refs: issue #271; parent #255; ADR-ARCH-044 decisions 1 and 6; ADR-ARCH-057 decision 3.

## Context
ADR-ARCH-044 decision 6 has the identity service sign with ES256 (P-256) keys in X.509 certificates,
registered through OpenIddict's X.509 path, so that OpenIddict orders them by their validity dates
(the not-yet-valid after the others, the furthest `NotAfter` first) and refuses the start when none is
valid (ID0088). Its "Raw ECDSA keys instead of certificates" alternative was rejected on the premise
that OpenIddict orders certificates, and raw keys only by registration order.

Delivering #271 showed the X.509 path cannot carry an ECDSA certificate, read on 2026-11-29:
- OpenIddict 7.9.0, `src/OpenIddict.Server/OpenIddictServerBuilder.cs`: `AddSigningCertificate`
  calls `AddSigningKey(new X509SecurityKey(certificate))`, which infers the algorithm with
  `key.IsSupportedAlgorithm` and otherwise throws ID0068 ("A signature algorithm cannot be
  automatically inferred from the signing key").
- Microsoft.IdentityModel.Tokens 8.23.0, `src/Microsoft.IdentityModel.Tokens/SupportedAlgorithms.cs`
  (unchanged on the main branch): `IsSupportedAlgorithm` returns false for an `X509SecurityKey`
  whose public key is neither RSA nor ML-DSA. A P-256 certificate supports neither ES256 nor RS256;
  creating its signature provider fails with IDX10634. No release supports it.

## Decision
1. **Signing keys.** Each configured signing certificate stays a PEM bundle of the identity host's
   settings, checked ECDSA P-256 at start. It is registered as an `ECDsaSecurityKey` built from its
   private key, its `KeyId` the certificate's thumbprint, signing ES256.
2. **Order, by the host.** Once, when the server's options are created at start, from the registered
   `TimeProvider` (the system's otherwise), as OpenIddict documents it for certificates
   ("Encryption and signing credentials"):
   - the certificates valid now, the furthest `NotAfter` first; the first one signs
     (`SigningCredentials.First()`);
   - then the certificates not valid yet, published in the JWKS and never first;
   - an expired certificate is not registered, and is logged.

   OpenIddict's post-configuration (`OpenIddictServerConfiguration.PostConfigure`) sorts the
   credentials with `List<T>.Sort`, an unstable sort under which two raw keys compare as equal, so the
   host does not rely on it: a post-configuration of the host's, registered after `AddServer` and
   therefore run after OpenIddict's, applies the host's order to `SigningCredentials` again. Re-ordering
   the list is enough, because OpenIddict reads it where it is used: signing takes
   `SigningCredentials.First()` (`OpenIddictServerHandlers.Protection.cs`), the JWKS enumerates it
   (`OpenIddictServerHandlers.Discovery.cs`), and `TokenValidationParameters.IssuerSigningKeys` is a
   deferred query over it (`OpenIddictServerConfiguration.cs`, after the sort). No limit is set on the
   number of certificates.
3. **Refusal, by the host.** When signing certificates are configured and none is valid now, the
   host refuses to start, naming the setting, in every environment: the equivalent of ID0088 for
   signing. Configured certificates and OpenIddict's ephemeral keys are never mixed.
4. **This supersedes, in ADR-ARCH-044, only the mechanism of decision 6 for signing**: the ordering
   and the refusal by OpenIddict's X.509 path, and ID0088 for signing; and the premise of its "Raw
   ECDSA keys instead of certificates" alternative. Decision 1 (ES256), the rotation's timing (a next
   certificate with a `NotBefore` at least 30 minutes after its deployment, a restart once it has
   passed, the former kept 30 days and 15 minutes), the storage in Doppler and Bitwarden, and the
   RSA encryption certificates, registered through `AddEncryptionCertificate` with OpenIddict's own
   ordering and ID0087, are unchanged.

## Consequences
- The host's tests check the order a token is signed with, with more credentials than `List<T>.Sort`
  handles by insertion (16), the size below which an unstable sort happens to keep equal elements in
  place; that implementation detail is not relied on.
- The JWKS publishes each key under its thumbprint, without `x5c`.
- ADR-ARCH-057 decision 3's in-process validation keys are these keys.
- Reopen this decision when Microsoft.IdentityModel supports ECDSA in `X509SecurityKey`: the
  certificates can then return to OpenIddict's X.509 path.

## Alternatives considered
- **RSA signing certificates (RS256).** Rejected: supersedes ADR-ARCH-044 decision 1 and ADR-ARCH-057
  decision 3, which validate ES256 only.
- **Waiting for IdentityModel.** No release supports ECDSA in `X509SecurityKey`.
