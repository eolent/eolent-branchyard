# Releasing

Today one package of this repository is published: **`Branchyard.Sources.Contracts`**, the types that other modules and add-ons use of the `sources` module (for example the reviews add-on, [eolent-branchyard-reviews](https://github.com/eolent/eolent-branchyard-reviews)). The modules, a host builder and the container image will be released the same way later.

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
