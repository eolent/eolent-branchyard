# Plan: publishing the modules, the host builder and the web pieces

- **Status:** Draft, a plan only. Nothing in it is built and nothing is released. It is parked until a first add-on or a second installation needs it.
- **Date:** 2026-12-25
- **Related:** [modules](../modules.md), [releasing](../releasing.md), [build journal](../building-on-eolent.md) (entries 40 to 44), [packages, lock files and licences](../agents/packages.md)

## 1. What this is for

Branchyard is one application. Its three modules (sources, templates, environments) exist only as source inside this repository, so the one way to add a module of your own is to fork the repository. This plan makes the modules reusable the way Eolent's own modules are: another repository references released packages, composes its own host, and keeps its own code apart.

What it gives:

- **Add-ons.** An add-on is its own repository that references Branchyard and registers its module in a host of its own. Today an add-on can only use the types of the sources and templates `Contracts` packages; it cannot extend the application itself.
- **Installations that follow releases.** An installation consumes a released version instead of building from source.
- **The plain image stays plain.** We publish one image (`ghcr.io/eolent/branchyard-host`). Whoever wants extras builds a composed host from the packages; we do not ship variants.

What it does not change: nothing in daily use. The image, the deployment kit and the screens work without packages. This is worth doing when the first add-on that extends the application, or the first outside installation that composes its own host, is near.

## 2. Where we are

The table describes the project files as of 2026-12-25 (`IsPackable` in the `Contracts` projects, the umbrella descriptions); step 2 re-checks it against the `.csproj` files before the package count is relied on.

| Piece | State |
|---|---|
| `Branchyard.Sources.Contracts` | Published (alpha), own version, tag `sources-contracts-v<version>`, workflow `release.yml`. |
| `Branchyard.Templates.Contracts` | Marked packable, not released by any workflow. |
| `Branchyard.Environments.Contracts` | Not packable. Nothing outside uses it yet, but the Environments layers and umbrella reference it, so they cannot be packed without it. |
| The three modules | Five projects each (Domain, Application, Infrastructure, Api, Contracts) plus an umbrella project whose description already reads "install this package and add the module". Not packable. |
| `Branchyard.Hosting` | `AddBranchyard()` and `MapBranchyard()`, used by `Branchyard.Host`. Not packable; it references the three umbrella projects. |
| Host image | Workflow exists, never run. |
| Web | The screens of the three modules live in `web/src/modules/*`, inside the application. Not a library. |
| Host data | The data context and the migrations are in `Branchyard.Host`, not in the modules (journal entry 44). |

## 3. What would be published

### 3.1 NuGet

| Package | Contents | Version |
|---|---|---|
| `Branchyard.Sources.Contracts`, `Branchyard.Templates.Contracts` | The types other modules use. Already the rule of ADR 0009: a consumer depends on these and on nothing else of the module. | Their own, as today. |
| `Branchyard.<Module>.Domain`, `.Application`, `.Infrastructure`, `.Api` for the three modules | The layers. A project reference becomes a package dependency when packed, so every layer the umbrella needs must be a package. | The Branchyard version (below). |
| `Branchyard.Environments.Contracts` | Referenced by every Environments layer and the umbrella, so it must be packed. Not part of the documented surface. | The Branchyard version. |
| `Branchyard.Sources`, `Branchyard.Templates`, `Branchyard.Environments` | The umbrellas: install one, add `SourcesModule` (and so on). | The Branchyard version. |
| `Branchyard.Hosting` | The host builder. Depends on the three umbrellas. | The Branchyard version. |

That is 17 new packages: 12 layer packages (3 modules times 4 layers), 3 umbrellas, `Branchyard.Hosting` and `Branchyard.Environments.Contracts`. The layers are needed because they are real dependencies of the umbrellas. Only the umbrellas, the `Contracts` and `Branchyard.Hosting` are documented as the surface; the layer packages say in their readme that they are an implementation detail and may change in any version.

`Branchyard.Environments.Contracts` is packed too, because every Environments layer and the umbrella depend on it. Unlike the other two `Contracts`, it takes the shared Branchyard version, since nothing outside depends on it yet; it gets its own version only when a consumer outside needs to stay on an old one. It is not listed as part of the documented surface.

### 3.2 npm

One package, **`@branchyard/web`**, with the module definitions of the three modules (their screens, messages and the generated types of their API) and one sub-path per module, so a host can take only some. It lists `@eolent/*` as peer dependencies at the exact version Branchyard was built with. This is the largest piece of work, because the screens must stop importing from the application (`../../generated`, `client-context`, the test helpers) and be built as a library. The application then consumes its own package from a workspace folder, which keeps one copy of the code.

### 3.3 Not published

- The web image (it bakes an installation's sign-in settings, journal entry 42).
- The `Branchyard.Host` project itself and its migrations (see question PQ5).

## 4. Decisions to make

Each question has the answer I would take. They are open until you decide.

**PQ1. One package per layer, or the layers inside the umbrella?** Proposed: one per layer, as Eolent does (see its [module author guide](https://github.com/eolent/eolent/blob/main/docs/module-author-guide.md) and [ADR 0009](https://github.com/eolent/eolent/blob/main/docs/adr/0009-cross-module-references.md); the exact section on layer packages is to be confirmed in step 1), so a package restores exactly like a project reference and no assembly is hidden inside another. Cost: 17 packages to keep in step. The alternative (the umbrella embeds the layer assemblies) means fewer packages but breaks the package tooling's view of dependencies; I would not take it.

**PQ2. How are the packages versioned?** Proposed: the `Contracts` keep their own versions (a consumer must be able to stay on an old `Contracts` across many releases). Everything else shares one Branchyard version, equal to the version of the host image, so "Branchyard 0.2.0-alpha.1" names the image, the modules and `@branchyard/web` together. Tags: `modules-v<version>` packs and publishes all of the shared packages, `host-v<version>` the image, `web-v<version>` the npm package; a check refuses a tag whose version differs from the number in the repository, as today. Release order is the order of that list. **How the shared packages depend on the Contracts:** with a lower bound only (`>= x`, what a packed project reference gives by default), where `x` is the `<Version>` of that `Contracts` project in the same commit (the packed project reference writes it; nothing is typed by hand), never an exact pin; so a consumer that stays on an older `Contracts` still restores, and the check in step 2 asserts the form.

**PQ3. How is the Eolent version handled?** Eolent releases all of its packages under one number, and Branchyard pins it centrally (`EolentVersion`). Proposed: a Branchyard release names exactly one Eolent version, says so in the readme of the umbrellas and in `@branchyard/web`'s peer dependencies, and an add-on that composes Branchyard must use the same one. An Eolent bump is a Branchyard release.

**PQ4. Does the trademark gate stay?** Proposed: yes, unchanged. While `TRADEMARK_CLEARED` is not `true`, only `X.Y.Z-alpha.N` versions pass `build/check-release-version.sh`, for every package and the image. So everything in this plan is alpha until you record the clearance.

**PQ5. Who owns the data context and the migrations?** Today `Branchyard.Host` does (`HostContext`, `Migrations/`), which is why journal entry 44 left them out of the builder. A composed host then has its own context and its own migrations, and every Branchyard upgrade that changes a table means that host generates a migration. That is the Eolent convention for hosts as far as I know, but it is the point most likely to hurt an add-on author. I would check it against Eolent's module author guide before the first step and, if modules can carry their own migrations, move ours into the modules first. This one can change the shape of the plan.

**PQ6. How does someone start a composed host?** Proposed: a documentation page and a working sample (the reviews add-on is the natural one), not a `dotnet new` template. A template can follow when two add-ons have shown what is common.

**PQ7. Names on npm.** Proposed: the scope `@branchyard`, reserved on npmjs.com by the maintainer. The nuget.org prefix `Branchyard.` is reserved for the same account (releasing, one-time setup).

## 5. Steps

Each step is its own pull request and leaves `main` working. Nothing here runs until the plan is taken up.

1. **Settle PQ5.** Read how a host takes the tables of its modules and whether a module can ship migrations. The output is a short note added to this plan that answers three things: how a host gets the tables of its modules, whether a module can ship its own migrations, and which of the two shapes (host-owned or module-owned migrations) the later steps assume. If modules can carry migrations, a step is added before step 2 to move them.
2. **Make the layers packable.** Package metadata (id, description, licence, readme, repository, symbols) for the layer projects, the umbrellas, `Branchyard.Hosting` and `Branchyard.Environments.Contracts`, in one shared props file so the `Contracts` project's block is not copied 17 times. Each layer package gets a readme that says it is an implementation detail that may change in any version; the check (below) fails a layer package without it. Extend `build/check-packages.py`, which today asserts "no dependency", to know the expected dependencies, kept in one file, `build/package-dependencies.json`, that lists each package with its expected dependencies and is checked in CI against the project references so the file and the projects cannot drift apart as the packages grow (the layers, the `Contracts` with a lower bound and the pinned Eolent packages), and still fail on anything else. The checks that gate each new package are: id and version as expected, metadata and licence, readme present (and the implementation-detail wording for a layer), symbols, repository and commit, exactly the expected dependencies and their form, and the pack's attestation.
3. **Release workflow for the shared packages.** `modules-v<version>`: pack all, run the checks of step 2 on every package, attest, publish behind the same two switches (`PUBLISH_ENABLED`, the `release` environment) and the alpha gate. Trusted publishing is already set up for this repository; the policy only needs the new workflow file name added on nuget.org.
4. **A restore test in CI.** A throw-away project outside the repository that references only the packed packages (from a local folder), composes `AddBranchyard()` and one dummy module, builds, starts and reaches `/health`. This is what proves the packages are enough; without it a missing dependency is found by the first outside user.
5. **The web as a library.** Move the module screens to a workspace package, build it, point the application at it, keep the screens test and the typecheck green. Then the `web-v<version>` workflow and an equivalent consumption test.
6. **Docs and the first consumer.** The "compose your own host" page, and the reviews add-on moved onto the packages as the proof. First real release of a package set, from a tag, with you approving the environment.

## 6. Risks and what is left out

- **Breaking changes are now public.** Today a change to a module breaks only this repository. With packages, a changed type is a break for others; the alpha label and the readme of the layers carry that until 1.0.
- **Schedule coupling to Eolent.** Each Eolent release means a Branchyard release if add-ons are to follow it (PQ3).
- **The web library is a real refactor** (step 5) and the one most likely to take longer than it looks.
- **Out of scope:** SBOMs beyond the provenance attestation, multi-architecture images, a `dotnet new` template (PQ6), signing of the web package beyond npm provenance.
