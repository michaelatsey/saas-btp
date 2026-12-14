# ADR-ARCH-071 — A module's pages: Razor components rendered as static HTML, in an optional project of their own, `SaasBtp.<Context>.Pages`

Status: accepted
Date: 2026-12-14
Refs: issue #318; ADR-ARCH-018; ADR-ARCH-022; ADR-ARCH-034; ADR-ARCH-059.

## Context
The identity host answers the sign-in pages itself, in the pass-through of OpenIddict's authorization
endpoint (ADR-ARCH-059 decisions 4 and 7, #318). They are HTML documents: a contact step with
Cloudflare's widget, a code step, the creation question and its answers, each with the authorization
request's parameters in hidden fields.

During #318's run the maintainer directed that the pages be Razor components (`.razor`) rendered as
static HTML, not strings built by hand. Placed in `SaasBtp.Identity.Adapters`, they broke
`ModuleSurfaceIsItsEntryPoint` (ADR-ARCH-034 decisions 2 and 7). Razor generates each component as a
public partial class, and a partial declared `internal` conflicts with it (CS0262). So the Adapters
project exposed types other than `IdentityModule`. A component that took an internal type as a
parameter also needed that parameter typed `object`. The attempt was withdrawn and the maintainer
decided to give the components a project of their own.

ADR-ARCH-034 decision 1 gives a module three projects. It leaves an adapter's own project to an ADR when
the adapter "brings a dependency the other adapters must not load". The Razor SDK and its public
generated classes are such a dependency: inside Adapters they break the module's single entry point.

## Decision
1. **A Pages project, optional.** A module may add one presentation project,
   `SaasBtp.<Context>.Pages`, in `apps/api/src/modules/<Context>/SaasBtp.<Context>.Pages/`, on the Razor
   SDK (`Microsoft.NET.Sdk.Razor`). It holds Razor components and their parameter types only. This
   amends ADR-ARCH-034 decision 1: its table gains this row, and a module without pages has no such
   project.

   | Project | Holds | References |
   |---|---|---|
   | `SaasBtp.<Context>.Pages` (optional) | Razor components rendered as static HTML, and their parameter types | the ASP.NET Core shared framework only; no project, no package |

2. **Nothing of the module in it.** The Pages project references no project and no package, and
   depends on no type of any module. A component receives everything it shows through its parameters:
   the texts, already chosen and filled, the values and the form fields. The texts stay in the module,
   in one place the tests read; the components hold the markup only.
3. **Referenced by its module's Adapters only.** No host, no other project of the module, its tests
   included, and no other module references it. The Adapters implement a port of `Features/Ports/` that
   takes the slice's page record and returns the page's HTML. They map the record to the components'
   parameters and render them with `HtmlRenderer` (Microsoft Learn, "Render Razor components outside
   of ASP.NET Core"). No ASP.NET Core type is in the port or its model (`OnlyEndpointsDependOnAspNetCore`).
4. **Its types are public.** Razor generates them so. ADR-ARCH-034 decision 2 still holds for Features
   and Adapters: every type other than `<Context>Module` is internal there, and no public member of the
   entry point names a type of the Pages project. So a host never needs one, and
   `HostsUseOnlyModuleEntryPoints` refuses a host that uses one. The Pages project grants no
   `InternalsVisibleTo`, and no type is made public elsewhere for it (no `object`-typed parameter in
   place of an internal type).
5. **Static rendering only.** No interactive render mode, no Blazor script, no script of the pages'
   own, no Razor Pages and no MVC (ADR-ARCH-018 decision 1). Every value is written as text or as an
   attribute, which Razor encodes; no value is written as raw markup (`MarkupString`).
6. **How each rule is enforced.** This amends ADR-ARCH-034 decision 7: its table gains these rows,
   checked by `apps/api/tests/SaasBtp.Architecture.Tests`. That test loads a module's Pages project
   through its Adapters, and its type rules over a module's assemblies include the Pages assembly.

   | Rule | Enforced by |
   |---|---|
   | Public types are allowed in a Pages project; `ModuleSurfaceIsItsEntryPoint` still allows only `<Context>Module` in Adapters, and no public member of the entry point names a Pages type | `ModuleSurfaceIsItsEntryPoint` (unchanged), `APagesProjectsTypesStayBehindTheEntryPoint` |
   | A Pages project has no `ProjectReference` and no `PackageReference`, references no framework but `Microsoft.AspNetCore.App`, and depends on no type of any module | `APagesProjectReferencesNothingAndDependsOnNoModule`: its project file, and type dependencies |
   | A Pages project is referenced by its own module's Adapters only | `APagesProjectIsReferencedByItsAdaptersOnly`: every project file of the repository |
   | A module has its Domain, Features and Adapters projects, a Pages project being optional, and no other project outside its `tests/` folder | `AModuleHasItsThreeProjectsAndMayHaveAPagesProject` |
   | A Pages project grants no `InternalsVisibleTo` | `InternalsVisibleToStaysInsideTheModule` |
   | A Pages project missing from a host's image | the build and the image check of ADR-ARCH-022 |

7. **The image.** A host whose module has a Pages project builds it: the root `.dockerignore` lets the
   project back in, and the host's `Dockerfile` copies its project file before the restore and its
   folder before the publish, as for the module's other projects (ADR-ARCH-022).

## Consequences
- The Identity module has `SaasBtp.Identity.Pages`: the sign-in pages' components (#318). Its
  Adapters implement `ISignInPageRenderer` with them, and `SignInPageTexts` (Features) stays the one
  place of contract.md section 7's texts and the pages' labels.
- The identity host's image copies `SaasBtp.Identity.Pages`. The API host's image is unchanged, since
  no module it calls has pages.
- A component's parameter types are public, but nothing outside the module's Adapters can reference
  them.
- Rendering is asynchronous, through the renderer's dispatcher, and takes one `HtmlRenderer` per page.
- The rest of ADR-ARCH-034 stands, decision 2's single entry point included.

## Alternatives considered
- The components in Adapters: rejected. Their generated public classes break
  `ModuleSurfaceIsItsEntryPoint`, as the attempt showed, and relaxing that rule for generated types
  would route around a guard.
- The components in Features: rejected. Features' types are internal too (ADR-ARCH-034 decision 2), and
  the Razor SDK would sit in the project of the use cases.
- Pages built as strings, every value encoded with `HtmlEncoder`: workable, and briefly in place during
  #318. The maintainer chose components, so that the markup is written as markup and encoded by Razor.
- Razor Pages or MVC views: rejected by ADR-ARCH-018 decision 1.

## References
- Microsoft Learn, "Render Razor components outside of ASP.NET Core" (`HtmlRenderer`, its dispatcher,
  `RenderComponentAsync`, `ToHtmlString`).
- C# compiler error CS0262, "Partial declarations have conflicting accessibility modifiers".
