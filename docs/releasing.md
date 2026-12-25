# Releasing

Today one package of this repository is published: **`Branchyard.Sources.Contracts`**, the types that other modules and add-ons use of the `sources` module (for example the reviews add-on, [eolent-branchyard-reviews](https://github.com/eolent/eolent-branchyard-reviews)). The container image of the host is released the same way (below, "The image of the host"); the modules, a host builder and the web pieces will follow later; the plan for that is [docs/plans/packages.md](plans/packages.md).

The release workflow (`.github/workflows/release.yml`) packs, checks and attests the package on every tag `sources-contracts-v<version>`, and publishes it to nuget.org only when the two switches below are on.

## The two switches that guard publication

1. The repository variable **`PUBLISH_ENABLED`** is `true`. Until a clearance of the name is recorded (the variable `TRADEMARK_CLEARED` is `true`), only an alpha (`X.Y.Z-alpha.N`) passes the gate of the pack job (`build/check-release-version.sh`).
2. The **`release` environment** has a required reviewer (the maintainer). The publish job waits for their approval every time.

The publish job asks nuget.org for a short-lived API key with **trusted publishing** (`NuGet/login`; the repository variable `NUGET_USER` names the nuget.org account) and pushes the package and its symbols. There is no long-lived API key. Only a commit of the default branch whose CI run succeeded is published. The actions of GitHub (`checkout`, `setup-dotnet`, `upload-artifact`, `download-artifact`) are pinned to their version tags, as in the other workflows of this repository, and kept current by Dependabot; the two actions of other publishers (`NuGet/login`, `attest-build-provenance`) are pinned to a commit.

## One-time setup (the maintainer, on the websites)

1. nuget.org, Trusted Publishing: add a policy for the account that owns the package, with the repository `eolent/eolent-branchyard`, the workflow file `release.yml` and the environment `release`. Optionally reserve the `Branchyard.` prefix for that account.
2. GitHub, settings of this repository: create the environment `release` with the maintainer as required reviewer, and add the repository variables `NUGET_USER` and `PUBLISH_ENABLED` (`true`).

## To release

1. In a pull request: change `<Version>` in `src/Branchyard.Sources/Branchyard.Sources.Contracts/Branchyard.Sources.Contracts.csproj`. A change that breaks a consumer (a type removed, a positional record changed) needs a new version, never the same one.
2. Tag the merge commit `sources-contracts-v<version>` once CI is green on it, and push the tag. The tag must equal the version, or the workflow stops.
3. Approve the `release` environment. The package appears on nuget.org after its validation.

A published version cannot be changed or reused. A mistake is fixed with a new version, and the bad one is unlisted.

## The image of the host

The workflow `.github/workflows/release-image.yml` builds the image of the host (the `Dockerfile` at the root: the application with the modules of this repository) on every tag `host-v<version>` and on request, and publishes it to `ghcr.io/eolent/branchyard-host:<version>` under the same two switches as the package: `PUBLISH_ENABLED` is `true` and the maintainer approves the `release` environment. The alpha gate applies to the version of the tag. The publish job checks that CI is green on the tagged commit and that the commit is on the default branch, refuses a version that is published already, pushes the image that the build job made (not a second build) under a staging tag (`staging-<run id>`), attests where it was built (GitHub artifact attestation, pushed to the registry beside the image) and only then sets the version tag, so a version tag never points at an image without an attestation. A failed run leaves at most a staging tag, never a version. No key is stored: the registry login is the job's own token.

The web image is **not** published: it bakes the sign-in settings of an installation (`VITE_AUTHORITY`, `VITE_CLIENT_ID`) into its files, so each installation builds its own from `web/Dockerfile` (`deploy/compose.yaml`).

To release it: tag a green merge commit of the default branch `host-v<version>` (for example `host-v0.1.0-alpha.1`), push the tag and approve the `release` environment. The first push creates the package in the registry as private: the maintainer makes it public once in the settings of the package (GitHub does not allow it from a workflow). A published tag cannot be reused; a mistake is fixed with a new version.
