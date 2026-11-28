# ADR-ARCH-058 — The Identity module is called by the identity host only, and the architecture rules that keep it apart

Status: accepted
Date: 2026-11-28
Refs: issue #258; parent #255; ADR-ARCH-018; ADR-ARCH-020; ADR-ARCH-034; ADR-ARCH-042; ADR-ARCH-043;
ADR-ARCH-057.

## Context
ADR-ARCH-034 decision 2 states that "every module under `apps/api/src/modules/` is called by the
API host", and its decision 7 enforces it with `ApiHostLoadsEveryModule`, which fails when the API
host does not call `Add<Context>Module` and `Map<Context>Endpoints` of every module it finds.

ADR-ARCH-042 decision 1 places the Identity context in a module of its own,
`apps/api/src/modules/Identity/`, with the single entry point `IdentityModule`, and in a host of its
own, `apps/api/src/hosts/SaasBtp.Identity`: "The API host never references the Identity module", so
that the signing keys (ADR-ARCH-044) and the delivery credentials (ADR-ARCH-045) stay out of the API
process. Its decision 6 states that no module other than Identity references a type of OpenIddict or
ASP.NET Core Identity. Its Consequences ask the delivery to extend the architecture tests of
ADR-ARCH-034 with both rules.

The two decisions cannot both hold once the Identity module exists: `ApiHostLoadsEveryModule` would
require the API host to call `IdentityModule`, which ADR-ARCH-042 forbids. The decisions index
records no partial supersession of ADR-ARCH-034 decision 2. A guard is never relaxed to get a build
green; it is changed on the basis of a decision recorded here (CLAUDE.md, Working rules).

What was read on 2026-11-28:
- `apps/api/tests/SaasBtp.Architecture.Tests`: `Solution.cs` finds modules and hosts by listing the
  folders under `apps/api/src/modules/` and `apps/api/src/hosts/`; `HostsUseOnlyModuleEntryPoints`
  already holds every host to a module's entry point and its Adapters project; `Il.TypeReferences`
  reads every type an assembly references, the compiled top-level statements included.
- ASP.NET Core Identity's `Microsoft.AspNetCore.Identity` and `Microsoft.Extensions.Identity.*`
  types ship in the `Microsoft.AspNetCore.App` shared framework, so a project with that framework
  reference can use them without any package reference. OpenIddict ships as packages only.
- `SaasBtp.Api.csproj` references `Microsoft.AspNetCore.Authentication.JwtBearer`, which brings
  `Microsoft.IdentityModel.*` (ADR-ARCH-038, ADR-ARCH-043): neither is ASP.NET Core Identity.

## Decision
1. **The Identity module is called by the identity host only.** For the Identity module, this
   supersedes ADR-ARCH-034 decision 2's sentence "every module under `apps/api/src/modules/` is
   called by the API host", and the matching part of decision 7's row "the API host calls every
   module's entry point". The identity host `SaasBtp.Identity` calls
   `IdentityModule.AddIdentityModule` and `IdentityModule.MapIdentityEndpoints`, and no other module.
   No other host references the Identity module, directly or through another project, the identity
   host's included: the API host calls every other module's entry point, and the health probe that
   ships in the API image calls none. The
   rest of ADR-ARCH-034 holds for both hosts, its entry point rules included: a host references a
   module's Adapters project only and uses no type of a module other than `<Context>Module`.
2. **The Identity set.** The projects that may reference OpenIddict or ASP.NET Core Identity are
   those under `apps/api/src/modules/Identity/` (the module's tests included),
   `apps/api/src/hosts/SaasBtp.Identity/` and `apps/api/tests/SaasBtp.Identity.IntegrationTests/`. The
   host is in the set because OpenIddict's server is registered on the identity host (#271). Every
   other project of the repository is outside it: the API host, the other modules and their tests,
   the migration runner, the tests under `apps/api/tests/`, and the libraries under `libraries/` and
   their tests.
3. **The names that identify the two blocks.** `OpenIddict`, `Microsoft.AspNetCore.Identity` and
   `Microsoft.Extensions.Identity`. A name matches when it equals one of them or starts with one of
   them followed by a dot. Package IDs are compared without regard to case, as NuGet compares them;
   type and assembly names are compared ordinally. `Microsoft.AspNetCore.Authentication.JwtBearer` and
   `Microsoft.IdentityModel.*` do not match.
4. **How each rule is enforced.** This extends ADR-ARCH-034 decision 7's table:

   | Rule | Enforced by |
   |---|---|
   | The API host calls the entry point of every module but Identity | `ApiHostLoadsEveryModule`, over every module whose context is not `Identity` |
   | No host but the identity host reaches a project of the Identity module or the identity host's project, nor references a type of the module's assemblies | `OnlyTheIdentityHostReferencesIdentity`: the `ProjectReference` items of each other host, read transitively, and the types its assembly references (`Il.TypeReferences`) |
   | The identity host references Identity's Adapters project, reaches no project of another module and no other host, references no type of another module, and calls `IdentityModule.AddIdentityModule` and `IdentityModule.MapIdentityEndpoints` | `IdentityHostLoadsOnlyIdentity`, its project references read transitively, beside `HostsUseOnlyModuleEntryPoints`, which still holds it to `IdentityModule` |
   | No project outside the Identity set references OpenIddict or ASP.NET Core Identity | `OnlyIdentityReferencesOpenIddictOrAspNetCoreIdentity`: the `PackageReference` and `GlobalPackageReference` items, by `Include` and `Update`, of every `*.csproj`, `*.props` and `*.targets` outside the set; and the types referenced by the build output of every project outside the set (`Il.TypeReferences`), which catches the shared-framework types no package brings |

   The last rule reads each project's own build output, so it needs the whole solution built in the
   configuration the tests run in. A missing output is a breach, never a pass.

## Consequences
- `ApiHostLoadsEveryModule` still fails when the API host forgets a module other than Identity.
- The identity host has its own OpenAPI document (ADR-ARCH-057 decision 9), its health endpoints
  and its JSON logs (ADR-ARCH-018); its readiness reports the dependencies it has, and it has none
  until the Identity context gets its database (#259).
- Running only `SaasBtp.Architecture.Tests` now needs the whole solution built first, since the
  OpenIddict / ASP.NET Core Identity rule reads every project's output. CI builds the solution before
  it runs the tests (`.github/workflows/ci-api.yml`). A stale output on a developer machine is read
  as it stands.
- A library or a module that needs OpenIddict or ASP.NET Core Identity needs an ADR first.

## Alternatives considered
- Removing `ApiHostLoadsEveryModule`: the API host could then forget Access, or any later module,
  with no test failing.
- Keeping ADR-ARCH-034 decision 2 and having the API host reference Identity: contrary to
  ADR-ARCH-042 decision 1, which keeps the signing keys and delivery credentials out of the API
  process.
- Checking only the package references of the project files: a project with the ASP.NET Core
  framework reference uses ASP.NET Core Identity's types with no package.
- Limiting the set to the module folder: OpenIddict's server is registered on the identity host
  (#271), and ADR-ARCH-042 decision 6 constrains modules only.

## References
- ADR-ARCH-034 decisions 2 and 7; ADR-ARCH-042 decisions 1 and 6 and Consequences.
- `apps/api/tests/SaasBtp.Architecture.Tests` (`Solution.cs`, `Il.cs`, `ModuleBoundaryTests.cs`), read
  2026-11-28.
