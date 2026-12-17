# Building Branchyard on Eolent

This is the journal of how Branchyard is built on top of [Eolent](https://github.com/eolent/eolent). Every change that adds code, scripts or infrastructure adds an entry with three parts (a change that only adds or edits documents, such as the module map, a PRD or an ERD, needs none; the documents are the record):

- **What Eolent gave for free**: entities, permissions, audit, jobs, generated screens, settings, anything we did not have to write.
- **What we had to write**: the code that is Branchyard's own.
- **Gaps**: what was missing, rough or surprising in Eolent, each filed as an issue on the Eolent repositories with a link. A gap is described with the public example template, never with a private installation's details.

Entries are written from what the change makes public: the merged code, the design document and the filed issues.

## Entry 0: the repository and its guard rails

- **What Eolent gave for free:** the contribution rules (DCO sign-off), the code-review standards (`.reviewbot.yaml` points at the hub's rules), the repository security settings used by the other Eolent repositories, and the outside-contributor handling of the review bot.
- **What we had to write:** a "Leak check" workflow. This repository is public and sits next to a private one that holds an installation's details; the check fails a pull request that contains internal names, and fails closed for pull requests from forks (which get no secrets) until a maintainer runs the maintainer workflow. Dependabot's pull requests get no Actions secrets either, so they take the same maintainer route (or the denylist can be stored as a Dependabot secret too).
- **Gaps:** none filed yet. To verify with the first outside pull request: that the commit status the maintainer workflow posts satisfies the required check next to the failed check run of the fork's own run.

## Entry 1: the host

- **What Eolent gave for free:** nothing, and that is the honest answer: preparing a server is outside what an application framework does. The constraints Eolent's own deployment notes already state (a private network, no secrets in the repository, secrets in a file readable by root only until Eolent has secret settings) are followed as they are.
- **What we had to write:** `host/10-setup-host.sh`, which turns an Ubuntu 24.04 machine into a Branchyard host (Docker with its data on a separate data disk, unattended upgrades), and a CI check for the scripts. The boundary is deliberate: this repository starts at "a machine with a data disk"; creating the machine, its network and its access rules is the installer's job, so nothing here is tied to one cloud.
- **Gaps:** none filed. Worth watching: the application will need the host's limits (the running cap), which is a setting Eolent's settings module should carry rather than a constant.
- **Second part (the engine, the proxy, the database, the egress rules):** `host/15-egress-rules.sh` (a chain of its own behind Docker's `DOCKER-USER`, re-applied whenever Docker starts, with a check that a container cannot reach the blocked addresses), `host/20-engine.sh` (Komodo from its own published Compose files at a pinned version, Core on `127.0.0.1` only), `host/30-proxy.sh` (Traefik on 443 with one wildcard certificate by DNS-01, reading labels through a read-only socket proxy; port 80 stays closed) and `host/40-database.sh` (the shared SQL Server on an internal network, no published port). Eolent gave nothing here either. Two surprises from the engine's 2.4 release: the passkey between Core and Periphery is gone (they pair by public keys on a shared volume), and even `GetVersion` needs credentials, so "Core is up" is checked as "Core answers HTTP".

## Entry 2: the application skeleton

- **What Eolent gave for free:** the whole empty application, from `eolent new Branchyard --tenancy single --web` at Eolent `0.2.0-alpha.8` (the packages and the web kit are on nuget.org and npm at that version): a host with sign-in through one OpenID Connect issuer, permissions, the identity, audit, settings and localization modules (the jobs module, which the poll job of `sources` needs, is added with that job), the OpenAPI description, health probes, a first migration, a web project with the platform screens (users, roles, audit log and settings; the jobs and webhooks screens appear only once the host has those modules), an architecture test project that applies Eolent's layer rules, a deployment kit (`deploy/`) with backup and restore scripts, and `AGENTS.md` / `CLAUDE.md` for coding agents. The single-tenant mode matches the module map: one built-in tenant, no tenants module.
- **What we had to write:** only what surrounds the generated code. The CI workflow (`.github/workflows/ci.yml`): build and test with locked restore, the manifest check, `dotnet format`, the host on a real PostgreSQL (the migration applies, `/health/ready` answers, a call without a token is refused), and the web project (typecheck, tests, build). A short "This repository" section in `AGENTS.md`, and the layout rows in the README. No module exists yet: `sources` comes in the next change.
- **Gaps:** the generated `Program.cs` fails the `dotnet format --verify-no-changes` check that the generated `AGENTS.md` lists ([eolent-dotnet#286](https://github.com/eolent/eolent-dotnet/issues/286)); we ran `dotnet format` once. The generated `DEPLOYMENT.md` and `deploy/.env.example` also say the web image does not yet check `WEB_CONNECT_ORIGINS`, though its `start-web.sh` does ([eolent-dotnet#287](https://github.com/eolent/eolent-dotnet/issues/287)); we corrected both here. Also worth knowing, not filed: `eolent new --here` refuses a folder that already has a README, so the application was generated in an empty folder and copied in, keeping our README; and the generated `AGENTS.md` is 21,947 bytes against its own limit of 22 KiB (22,528 bytes), so only about 580 bytes are left for repository-specific rules (the short section added here uses most of that). The template's deployment kit fronts the application with Caddy, while the design here puts Traefik in front of the environments; the two are separate (the kit serves Branchyard itself), and the choice is left for the deployment step.

## Entry 3: the sources module

- **What Eolent gave for free:** the module template (`eolent module add`, `eolent entity add`: five layer projects, the manifest, the test host with two tenants and a user with no grants, the architecture rules that fail a build when a layer reaches where it must not), tenant isolation and the version token on every row, audit entries (the password and the author's name are declared sensitive in the manifest), the outbox for events, `If-Match` and `Idempotency-Key` handling, cursor lists (`filter[...]`, `q`, `limit`), settings declared in the manifest, and, for the credential, the record-secret mechanism of Eolent ADR 0026 (`RecordSecret`, the secret column registry for key rotation). That ADR answered the PRD's open question about how a per-record secret is stored.
- **What we had to write:** the three entities and their rules, which are Branchyard's own: the source lifecycle (a changed address or user name clears the credential, a source never becomes active without one), the address policy (https, allowed host names, no credentials in the address), the project and pull request rules (fork detection, the state transitions and reopening), the lookups of the Contracts (including `ambiguous` for a key that two sources share), the check constraints, unique keys and composite tenant foreign keys of the ERD, and the tests: unit tests of the rules, use-case tests over lists in memory, HTTP tests of permissions, tenants, versions and idempotency, an architecture test that the Contracts hold no credential and no dependency, and data tests on a real PostgreSQL (unique keys, checks, foreign keys, a race of eight writers for one pull request, query translation). The Contracts are their own project with its own version, packed and checked in CI (`contracts package`).
- **Gaps:** `eolent entity add --field ... values=` accepts only capitalised codes, but the ERD fixes lower-camel codes (`bitbucketServer`, `needsCredential`), so those columns are plain strings with their set enforced by check constraints and the domain. The `secret` field type forces a property name ending in `Password` (or similar) on the entity, so the ERD's `credentialEncrypted` is the property `Password` (the ERD now says so). Eolent's list conventions refuse a blank filter value and a blank `q`, while the PRD (R6) says a blank filter value filters nothing: the use cases treat blanks as nothing, the HTTP API follows Eolent and refuses them, and "every state" is asked for by naming all four. The check constraints are written for PostgreSQL (boolean literals).

## Entry 4: the code host client

- **What Eolent gave for free:** `eolent client add` showed the shape (an interface in Application, an implementation in Infrastructure, registered with `AddEolentHttpClient`), and the platform pipeline gave the time limits, the repeat of reads only, the circuit breaker, no redirects and a log line per attempt with no header, query or body: PRD H4 needed no code of ours. The secret of a record came back from `RecordSecret.Reveal`.
- **What we had to write:** the interface in the module's own terms (`ICodeHostClient`: connection test, repositories, open pull requests, one pull request, branch head), the Bitbucket Server client that maps the 1.0 REST interface to it (paging, the `latestChangeset` and `latestCommit` head fields, fork detection from the source repository, clone addresses cleaned of the user name the host puts in them, a version floor of 4.4.1, every failure reduced to one of the stable names), `CodeHostService` (connection test, discovery) and their two operations, and the tests: one per failure of H5 and per version difference of H6 over scripted answers, use-case tests over a fake client, HTTP tests of permissions, tenants and what a response may show.
- **Gaps and decisions:** (1) the answers in `tests/Branchyard.Sources.Tests/Fixtures/` are written by hand from the documented interface, not recorded from a real 4.4.1 server (PRD open question 2 stays open; the repository listing without a host key uses `/repos`, which is unconfirmed for 4.4.1). (2) PRD H8 first said to register the client without the private-address guard; the platform offers `AllowedNetworks` per client (Eolent ADR 0025), which keeps pinning, the `https` rule and the refusal of metadata addresses. Decided 2026-12-11: use it, and H8 says so; the operator lists the host's network in configuration, and `http` works in Development only. (3) Discovery does not read the default branch (one more call per repository); the poll refreshes it. (4) The branch lookup of K3 is in the client and not yet in the Contracts. (5) Decided 2026-12-11: a project is followed when it is added (PRD P3), a blank filter or search is refused with a 400 as in every Eolent list (PRD R6), build status stays out of v1, one permission serves deactivating and reactivating, project addresses stay https-only, and the commit email stays as it is.

## Entry 5: the poll and the refresh

- **What Eolent gave for free:** the scheduler and the jobs module (`eolent job add` wrote the job class, its registration and its manifest entry; the host needed `AddModule(new JobsModule())`, `AddEolentJobs()`, `MapEolentJobs()` and a migration for four tables): cron with a time zone and a calendar, one run per occurrence across instances, retries, a run permission, `POST /api/v1/jobs/Sources.Poll/actions/run`, the `system` actor in the audit entries of what the poll changes, the outbox for the events, and the platform's ambient tenant, which flows into the scopes the poll creates.
- **What we had to write:** the poll itself, which is Branchyard's: reading a whole project before writing anything, the one-by-one lookup of a pull request that left the list (`gone` only when the host says it does not know, never because of an outage), the upsert and the state transitions with their events, a request budget per source and poll and the order "least recently polled first", the rule that a failure of the whole source stops asking it while one missing repository does not, the ten second limit of a refresh counted from the source's last poll, the two refresh operations, the refresh of the display name and the default branch (one more client method), the branch lookup of K3 in the Contracts (`IBranchLookup`, version `0.1.0-alpha.2`), and the tests: the poll over a scripted host (every requirement of R1 to R5, R7, H5, H7), HTTP tests of the refresh, data tests of the new queries on PostgreSQL, a smoke run of the host against PostgreSQL with the scheduler running.
- **Gaps:** the unit of work refuses a second commit after a failed one, so a lost race is skipped to the next poll instead of retried at once, and the optimistic check is the whole save, not each row as ERD section 4 sketches (the outcome is the same: nothing stale is written). `workingDays` has no Germany calendar, so public holidays are polled (PRD R1 says so). The poll could not be run end to end against a real host here: the platform refuses loopback addresses, and no 4.4.1 server was available. Build status is not started (decided out of v1).

## Entry 6: the Pull requests screen

- **What Eolent gave for free:** the web kit: the shell with its menu, routes and permission checks, the typed client generated from the host's description (`eolent web sync`), the data grid, the paged list hook, the address-bound record selection, problem display and the message catalog (English and Czech).
- **What we had to write:** the screen itself. `eolent entity add --ui` writes a screen with create and edit forms for an entity of its own path; pull requests are written only by the poll and live at `/api/v1/pull-requests`, so the screen is hand-written in the same style: a read-only list with a state filter (one state, or every state as a comma-separated `filter[state]`; open by default), a project filter, a text search sent as `q` (a blank search sends nothing), the detail of one pull request with a link to the host, and a refresh of the chosen project for people who hold `Sources.PullRequests.Refresh`. The 429 of the ten-second gap is shown with the platform's problem display.
- **Gaps:** there is no screen yet for code hosts and projects, so they are still managed through the API; refresh works per project only (the source-wide refresh is in the API). The columns cannot be sorted in the grid (the API sorts newest host update first).

## Entry 7: the templates module, first part (templates and host-name pools)

- **What Eolent gave for free:** the same as for `sources` (the module template, tenant isolation and the version token, audit, the outbox, `If-Match` and idempotency handling, cursor lists with `q`, the manifest check), so `eolent module add Templates` produced a module that built and passed its own tests before any rule was written.
- **What we had to write:** the template with its rules (a name unique without regard to case, a pool of lower-case host names that belongs to one template only), the pool as a child entity saved as a whole under the template's version (a change of the pool moves the template's own row, so a second editor with the old version is refused), deactivate and reactivate, the lookups of the Contracts including the current pool (K4), the events, the migration, and the tests: use-case tests over lists in memory, HTTP tests of tenants, permissions, versions and the pool, and data tests on a real PostgreSQL (unique keys, the check constraint, query translation, the version moving with the pool). The module is built in slices: versions, the checker and publishing follow.
- **Gaps:** none found in Eolent for this part. A note for readers: the data layer sets the version token on a save, but the refusal of a stale one is the endpoint's `CheckIfMatch`, so a test of "two editors" goes through HTTP, not through two database contexts.

## Entry 8: the templates module, second part (the checker)

- **What Eolent gave for free:** nothing for this part, and nothing was needed: the checker is a pure function of the text (no database, no HTTP, no kernel type), which is what let it be written and tested first, apart from the draft entity that will store its result. The layer rules still apply to it (it lives in the Application project, which bans EF Core and ASP.NET Core, and uses neither).
- **What we had to write:** the reader of restricted YAML (PRD C10) on the parser events of YamlDotNet, so that nothing is resolved or converted (no anchors, aliases, tags, merge keys, repeated keys, second documents; every value is text; the length is counted in Unicode characters; the depth is capped); the template language as one list of settings (C5: any other setting is an "unknown setting", never ignored); and the rules C1 to C8, each with the path of its setting, returning every error at once (V1) and the normalised definition in start order when there are none. The tests are table-driven, one case per rule, plus one that every setting outside the language is refused.
- **Decisions the PRD did not make** (written into the PRD, section 4): the text's `name` and `hostNames` (they are in the PRD's own example) are checked but not kept, because the template owns its name and its pool (K4); `database` is required (`none` or an engine with a name), so a missing one is an error and not an implicit `none`; the defaults and ceilings of C7 (open question 3) are 512 MB and 0.5 CPU, up to 4 GB and 2 CPUs, as values of `CheckerLimits` the installation can change; a bare `after: x` is the same as `after: [x]`; a build path (`dockerfile`, `context`) stays inside the repository; C9's "a pool is required when a component is exposed" is checked here against the size of the template's current pool, and "free of every other template's pool" stays with the template (slice 1).
- **Gaps:** the scanner of YamlDotNet 18.1.1 throws `InvalidOperationException`, not its own exception, for some malformed text (`database: [none` followed by `components: }`); the reader catches both. The licence list of the dependencies (`THIRD-PARTY`) does not exist in this repository yet; YamlDotNet is MIT.

## Entry 9: the environments module, first build (deploy and destroy)

- **What Eolent gave for free:** `eolent module add Environments` (five layers, the test host with two tenants, the manifest check), the job scheduler for the worker (`Environments.Work`, every minute, one run at a time per tenant), secret settings for the engine's API key (encrypted with the key ring, never returned by the API), `RecordSecret` for the generated secrets of each environment (one protected column, registered for key rotation), the outgoing HTTP pipeline (`AddEolentHttpClient`: time limits, no redirects, a circuit), `If-Match` on Destroy, `Idempotency-Key` on Deploy, the permission checker for "own or any" (PRD E3), the generated web client and the kit's confirmation dialog for Destroy.
- **What we had to write:**
  - **The renderer** (`Application/Rendering/ComposeRenderer.cs`): a pure function from a template version's definition, the chosen clones, the secrets and the proxy settings to one Compose file. It writes only an allowed list of service keys (`image`, `build`, `command`, `environment`, `depends_on`, `restart`, `mem_limit`, `cpus`, `labels`, `networks`) and checks its own output against that list. It refuses privileged mode, volumes, published ports, the engine's socket, a clone outside the clone root, a build path leaving its repository, unknown placeholders and unknown secrets. Every value is a double-quoted scalar with `$` doubled, so Compose interpolates nothing. Exposed components get Traefik labels for `<component>-<host name>.<root domain>`. It is tested against a golden file of the PRD's public example template (`tests/.../Fixtures/render/web-shop.compose.yaml`; `BRANCHYARD_UPDATE_GOLDEN=1` rewrites it).
  - **The engine adapter** (`Infrastructure/Komodo/`) behind `IEnvironmentEngine`. Deploy creates or updates one Komodo Repo per built component, pinned to the resolved commit and cloned to `<clone root>/<stack>-<component>`. It runs `CloneRepo` and waits for its update, then creates or updates one Stack with the rendered `file_contents` and `run_build: true`, then runs `DeployStack`. Destroy runs `DestroyStack` (with orphans), then deletes the Stack and the Repos. The state is read from `ListStacks`.
  - **How the Komodo client was written:** Komodo is GPL-3.0 and this repository is Apache-2.0, so no code of Komodo (not its Rust client, not its TypeScript client) is copied, linked or generated from. The client is written by hand from the public API documentation of Komodo Core 2.4 (the request and type pages of the `komodo_client` crate on docs.rs, and komo.do). It covers only the requests and fields used here: every request is `POST <address>/<read|write|execute>/<Request>` with the parameters as the JSON body and the `X-Api-Key` / `X-Api-Secret` headers. Its tests run against JSON answers written in the documented shapes (`tests/.../Fixtures/komodo/`), not recorded from a live Core.
  - **The module:** environments and deployments, the resolution of each built component's ref to a commit through the `sources` Contracts (default branch, a typed branch, or an open pull request that is not from a fork), the host name from the template's pool, the limit of living environments, the worker, the API (list, get, deployments, create, redeploy, destroy, and the options of the New environment form) and the Environments screen (list, New environment, detail with the last deployment, its error text and Destroy).
- **Decisions of this build (they narrow the PRD; the PRD and ERD stay the target):**
  - No database (PRD D6): a version whose engine is not `none` is refused at deployment.
  - No stop, start, expiry, follow, preview or capacity queue: one living environment by default (`Environments.MaxEnvironments`). (Stop and start came with Entry 16.)
  - The slots of a deployment are kept as JSON on the deployment row, not as a table.
  - The generated secrets are one protected JSON column per environment. The stored copy of each rendering has placeholders instead of the values, and the failure text is redacted (the value, base64 and hex) before it is cut and kept.
  - The work at the engine is never done inside a request: a deployment that is asked for waits at most a minute for the worker.
- **Gaps:**
  - Published template versions come from the templates module's contract (`ITemplateVersionLookup`), which that module did not offer yet; a stand-in registered "nothing is published". Entry 13 replaced it with the real lookup and removed the stand-in.
  - Not confirmed against a live Komodo: the HTTP status codes of its errors, and whether `UpdateStack` accepts a name for `id` (the adapter always sends the id it found).
  - Komodo clones under its periphery's repository directory; the clone root setting must match the path the periphery and the Compose build see (`/etc/komodo/repos` by default).

## Entry 10: the templates module, third part (drafts)

- **What Eolent gave for free:** the version token and `If-Match` handling for the second-editor rule (X1), the unit of work, tenant isolation and audit for four new tables, the manifest check (`EOLENT_UPDATE_MANIFESTS=1` rewrote the operations) and `eolent migrations add`, which wrote the migration from the model.
- **What we had to write:** the version entity and its parsed rows (components, settings, waits), the store that loads the whole graph, the use cases (start a draft from a text or a copy of another version, replace its text, discard it, read it again with the errors it has now), the five operations, and the tests: use cases over lists in memory, HTTP tests of tenants, permissions and the two-editors rule, and data tests on PostgreSQL (one draft per template, the frozen-row constraint, the shape of a component, unique names, the replacement of a draft's rows in one save, the discard cascade).
- **Gaps:** (1) EF Core refuses a restricting key from a wait to the component it waits for when both are removed in one save ("association severed") whatever the order, so both keys of a wait cascade; SQL Server would refuse that (two cascading paths), which the ERD now says. (2) The ERD had no order for the settings of a component, so `ComponentSetting` got a `position`. (3) The checker's output of a draft with errors is only a count in the row; the errors themselves are produced again when the draft is read, against the pool the template has then.

## Entry 11: the templates module, fourth part (publish and retire)

- **What Eolent gave for free:** the version token and `If-Match` for both operations, the outbox for the two events (saved with the change), tenant isolation, audit, and the manifest check that now also validates the new dependency on `sources`.
- **What we had to write:** `Publish` and `Retire` on the version (the domain refuses anything but draft to published to retired), the publish use case (check again against the current pool, resolve each build repository through `IProjectLookup`, freeze with the next number and the SHA-256 of the text, announce), the retire use case, the two endpoints and permissions, and the test doubles: a list-backed project lookup, and `sources` added to the tests' module set because the manifest now depends on it.
- **Decisions the PRD did not make** (PRD V7): errors of publish are validation errors with the path of the setting; the number is highest plus one with the unique index as backstop, not a serialisable transaction, because a template has one draft; a deactivated template cannot publish.
- **Gaps:** a template with more than 200 versions loses its oldest from the list without a sign (found by the review of the previous slice, not fixed); the lookup of a published version for `environments` (K2) is still the placeholder there.

## Entry 12: what the reviews add-on needs from sources

- **What Eolent gave for free:** `IAuditTrail.RecordAction` for the audit entry of each clone credential handed out (committed with the unit of work, so no credential leaves without its entry), `RecordSecret` to reveal the stored password at that moment, and `eolent migrations add` for the new column.
- **What we had to write:** the target branch and the draft flag in `PullRequestInfo` (PRD K2, R9); the draft flag read from Bitbucket Data Center 8.18 and later (`draft`), kept as unknown (null) on older servers, compared by the poll so a change of the flag alone is an `updated` event, which now carries the flag; and `ICloneCredentialLookup` (PRD K6), the one exception to K4, with its same-host rule (scheme, host and port of the clone address against the source's address, no user information) as a pure function with table tests.
- **Gaps:** the `draft` field of the 8.19 fixture is written by hand like the rest of the fixtures (PRD question 2), not recorded from a server. The build status of a commit is still out of scope, so the reviews add-on does not wait for checks yet. Branchyard cannot tell whether a source's account can only read; the installation chooses the account.

## Entry 13: the templates module, fifth part (the version lookup for other modules)

- **What Eolent gave for free:** the tenant filter of the data layer, so the lookup never names a tenant and another tenant's version reads as an unknown one; the module registration through `TryAdd`, so the environments module's tests still swap in their own lookup; the manifest check, which already knew `environments` depends on `templates`.
- **What we had to write:** `TemplateVersionLookup` in the application layer (the contract `ITemplateVersionLookup`, PRD K2, K3): one published or retired version by id, and the published versions of a template, highest number first. The definition is assembled from the rows frozen at publish (components in start order, settings in the order written, `after` as names), as the ERD says, not parsed again from the text. Two store reads without tracking, and tests named after K2: a published version is found, a draft is not offered, a retired one is not offered to new environments but can still be read, an unknown id is null, the components match the frozen text, and on PostgreSQL another tenant sees nothing.
- **Decisions the PRD did not make:** the rows keep no written order of `after`, so the lookup gives those names in start order; the list returns at most the same 200 as the module's own list.
- **Gaps closed:** the "nothing is published" stand-in in `environments` is gone. The environments manifest depends on `templates`, so a host with `environments` always has the real lookup.

## Fix: time zone data in the image

The first start of the image on a server stopped at once: the module set was refused because the sources module's poll job names the time zone `Europe/Berlin`, and the Alpine base image has no zone files, so .NET knows no IANA zone. The tests and local runs never saw it, because the build machine has the zone files. The image now installs `tzdata`. Lesson: a job schedule with a named time zone is a dependency of the image, not only of the code; a smoke start of the built image catches it, so CI now builds the image and runs it with `--migrate` against its PostgreSQL service.

## Fix: settings that a single deployment can set

The first real deployment could not configure the environments module: its settings, and the sources module's, were declared `global`, and a single deployment offers no operation for global values (`/api/v1/host-settings` is for host operators, who do not exist there; `/api/v1/settings` answers 404 for a global setting). The specification says a single deployment sets global values in its configuration, but the .NET kernel of this version reads global values only from the database and the manifest's default. Every setting of both modules is now `tenant`, read in the current tenant's context (the built-in tenant here, and the bound tenant in the jobs), and an architecture test keeps it so. Lesson: a setting's scope is a promise about who can change it; check it against the deployment mode, not only against the code that reads it.

## Fix: environment variable names with a dot

A .NET application reads a connection string named `Main.Db` from the variable `ConnectionStrings__Main.Db`, and the container engine passes such a name as it is. The template checker and the renderer both refused every name with a dot, so a template could not configure such an application at all. Both now accept letters, digits and `_`, not starting with a digit, with single dots inside (`A.`, `.A` and `A..B` stay refused); the two rules are the same regular expression, and tests on both sides pin them.

## Fix: changes through the web proxy failed with 412

Caddy compressed every response, the API's included, and it changes the ETag of a compressed response (`"…"` becomes `"…-gzip"` or `"…-zstd"`). The host compares `If-Match` with its own tag, so a change sent with the tag the browser received was refused as a stale version (412), on every record. `web/Caddyfile` now compresses everything but `/api/*`; tried on the running installation (a PUT with the received tag: 412 before, 200 after; the web's files are still compressed). The generated web project has the same file: reported upstream with the same fix.

## Entry 14: the templates module, sixth part (the Contracts as a package)

- **What Eolent gave for free:** nothing for this part; it follows the way `Branchyard.Sources.Contracts` is packed.
- **What we had to write:** the package metadata of `Branchyard.Templates.Contracts` (its own version, `0.1.0-alpha.1`, not the one of Eolent; Apache-2.0; README; symbols), the README that says what another module may use, the second pack in the `contracts package` CI job with the same two checks for each package (no dependency, holds the README), and `ContractsTests`: no dependency but the framework, no draft state, and no text of a definition and no host-name pool in a version (PRD K2, K4).
- **Gaps:** nothing is published to a feed yet: the package is packed and checked in CI only, as the sources one was when it was first packed.

## Entry 15: the environments module, the database of an environment

- **What Eolent gave for free:** two settings with a secret value type (the administrator password is encrypted and never returned), the migration command for the two new columns, the manifest check that the settings are declared.
- **What we had to write:** the port `IEnvironmentDatabase` and its SQL Server adapter (create or repeat, drop), the settings and a configuration reader that says when the server is not set up, the reserved secret `database.password`, the name and login of the environment, the connection string and the `database` network in the renderer, and the two steps in the worker: make before the engine is called, drop after it has removed the stack.
- **A mistake the real server found:** the first statements used `QUOTENAME` inside `EXEC(...)`, which SQL Server refuses; fakes could not show it. The adapter now builds each statement in a variable. CI runs the adapter tests on a SQL Server in a container; without a connection string in `BRANCHYARD_TEST_SQLSERVER` they are skipped.
- **Gaps:** the connection pool keeps connections made with an old password, so tests clear it; a template that wants a second database for one environment is not possible (one name per environment).

## Entry 16: the environments module, stop and start

- **What Eolent gave for free:** the `If-Match` precondition and the ETag of the record for both operations, the permission checks, the manifest check that the operations and the two settings are declared, the migration command (a column and two widened check constraints).
- **What we had to write:** the wanted state `stopped` and `StoppedAt`; `HoldsPlace`, the ERD's one definition of a place of the running limit, as one property that the create and the start both use; the service's stop (wanted at once, a waiting deployment cancelled), start (a deployment of the reason `start`, with the last refs or the named ones) and the refusal `NoPlace`; the engine's `StopAsync` (Komodo `StopStack`, which keeps the data; a missing stack is not an error); the worker's step that reads a stopped environment's state every run and stops containers that run (a server restart, a stop that failed), and the system's stop of a failed first deployment (PRD D3).
- **Decisions:** `Environments.MaxEnvironments` (default now 10) counts all environments that exist and the new `Environments.MaxRunning` (1) counts the places; a start without a free place waits in the queue (Entry 18); the observed state `failed` of a failed first deployment is replaced by `stopped` once the engine confirms, and the failure stays on the deployment.
- **Gaps:** the check of the running limit was a read and then a write (closed by Entry 18: only the worker grants places). No expiry, extend or grace period yet (PRD E5), no events, and the web screen has no Stop and Start buttons: it comes with the next regeneration of the API description.

## Entry 17: the environments module, expiry and extend

- **What Eolent gave for free:** the settings declared in the manifest, `If-Match` and the ETag on the new operation, the migration command.
- **What we had to write:** `Workdays` (`Add`, `Between`, a pure helper with its own tests: weekends skipped, the time of day kept, `Between` the inverse of `Add`); `ExpiresAt` and the computed `DestroyAtOf`; the worker's expiry step (a running environment past its expiry is stopped, a stopped one past the grace is destroyed, both through the stop and destroy the earlier slices built); the extend operation and its limit; `expiresAt`, `workdaysLeft` and `destroyAt` in the response; a test clock.
- **A hand edit of a generated migration:** the column default of `ExpiresAt` is the year 1, which would have stopped every existing environment at the next run, so the migration first gives them the default life from now.
- **Decisions:** UTC workdays without holidays; an extension adds to the expiry, not to now (unless it has passed); starting an expired environment gives it the default life.
- **Gaps:** no events (`expiring` one workday before, `extended`), no warning in the web yet, and the grace period is the same for every environment.

## Entry 18: the environments module, the queue for capacity

- **What Eolent gave for free:** the migration command and the check constraint support, the manifest check (no new operation: the queue shows in the responses).
- **What we had to write:** `Deployment.WaitingFor` (`capacity`), `Places` (the holders and the queue, as pure functions), the worker's grant step, the position of each waiting environment in the response, and the removal of the `NoPlace` refusal of Entry 16: a create or a start now joins the queue.
- **Decisions:** the race on the last place (the ReviewBot finding of #38) is closed by construction and not with a lock: a request never takes a place, only the worker does, and the job runs one at a time; the grant runs after the stops of the same run, so a stop that is confirmed lets the next one in at once; the wait for a build slot is not separate (one build at a time).
- **Gaps:** no event when a place is granted, no limit on the length of the queue, and a second worker (another host running the same job) would need a lock around the grant.

## Entry 19: the environments module, the events

- **What Eolent gave for free:** `IOutbox.Publish` saves an event with the change, the manifest lists the events and the checks validate them; the same outbox fake pattern as in the templates module.
- **What we had to write:** `EnvironmentsEvents` (the names and two data records: ids, states, the host name and the reason, never a person or a secret), the publishing in the service (created, started, extended) and in the worker (deployment started, succeeded, failed; ready, failed, stopped, destroyed; expiring), `Environment.ExpiringNoticeFor` and its migration, and the events in `module.json`.
- **Decisions:** `stopped` follows the engine's confirmation and not the request, so a consumer sees what is true; `expiring` is once per expiry and not a timer, which makes it safe to run again and lets an extension earn the next one; `upgraded` waits for E8.
- **Gaps:** nothing consumes the events yet (the web shows no notifications), and a late `expiring` for an environment created with less than a workday of life is sent at once.

## Entry 20: the web, stop, start and extend

- **What Eolent gave for free:** the typed client regenerated from the host's description (`eolent web sync`, here the two steps by hand: `--openapi` writes the file, `npm run api:generate` types it), `Allowed` for the permission, `useChange` for the pending state and the problem text, `ifMatch` for the precondition.
- **What we had to write:** on the environment detail, Stop and Extend (a choice of 1, 2, 3 or 5 workdays) for a running environment and Start for a stopped one, all behind `Environments.Environments.ChangeOwn`; the rows "Stops on" (with the workdays left), "Destroyed on" and the queue position of a request that waits for a place; the texts in English and Czech; two tests.
- **Decisions:** Stop asks no confirmation (it keeps the data, and Start brings it back); Start sends no refs, so it resolves the last ones again (the other refs are the redeploy form, a later slice); the OpenAPI text of Start now says that it queues.
- **Gaps:** no redeploy or start with other refs from the screen, no list columns for the expiry, no notices of the `expiring` event (nothing consumes the events yet).

## Entry 21: the environments module, follow

- **What Eolent gave for free:** the migration command, the manifest check (the choice gained `pinned`, the responses `pinned` and `followNotice`), the regenerated web client.
- **What we had to write:** `DeploymentSlot.Pinned` (kept in the deployment's JSON, so no column), `EnvironmentService.FollowAsync` (the whole rule, called by the worker for each running environment before the grants, so a followed move is built in the same run), the reason `follow` (a requester that is null: the system), `Environment.FollowNotice`, one migration (a column and the wider reason constraint; its Down turns `follow` rows into `redeploy` before the old constraint returns), the notice row on the web, six tests with a pull request fake that can move and close.
- **Decisions:** a slot follows unless pinned; a head that failed is not retried until it moves again; a closed pull request is a notice and not an undeploy; stopped or waiting environments are left alone.
- **Gaps:** the create form has no pin choice yet (the API has), a waiting request keeps the commits it was made with (the PRD's "as they are when it runs" is not built), and the poll of `sources` decides how soon a move is seen.

## Entry 22: the environments module, the preview

- **What Eolent gave for free:** the permission and operation declarations in the manifest (the check keeps them in step with the endpoint), the regenerated web client.
- **What we had to write:** `EnvironmentService.PreviewAsync` (the slots resolved as a redeploy would, the renderer called with placeholders, no write), the endpoint and `PreviewResponse`, the permission `Environments.Preview.Read` (the PRD's name), the preview panel on the web detail (a Preview button for whoever holds the permission), five tests.
- **Decisions:** the preview reuses the pure renderer, so it cannot drift from a deployment (a test compares them); it needs a database setting only for a template with a database, as a deployment does; a destroyed environment has nothing to preview.
- **Gaps:** no preview with other refs than the last ones (the redeploy form is a later slice), and the grants of the tester role are in the installation, not here.

## Entry 23: the web, redeploy and pin

- **What Eolent gave for free:** the typed client regenerated from the host's description, `Checkbox` of the kit, `useChange` and `ifMatch` as in the other buttons.
- **What we had to write:** a pin choice (a checkbox for a pull request, in the create form and the redeploy form), `componentsOf` (one place that turns the choices into the request's components: a component left on its default is not named), the Redeploy form on the detail of a running environment (a row per component of the last deployment, with "keep the current ref, resolved again" as its default, a branch by name, or a pull request), `projectId` in the API's slot so the form can list the open pull requests of each repository, texts in English and Czech, two tests more and the create test extended.
- **Decisions:** a redeploy names only what the person changed, so it keeps the others as the API does; the form reuses the create form's `ComponentRef`, so the rules of what can be chosen are in one place; Start still sends no refs.
- **Gaps:** moving a component that is on a pull request back to the default branch from the redeploy form (type the default branch by name), and the replacement of a waiting deployment (the API refuses a redeploy behind a waiting one, and the form shows that refusal).

## Entry 24: the environments module, the log tail and the first maintenance job

- **What Eolent gave for free:** the job registration and its manifest entry, the settings module (`Environments.LogRetentionDays`), the migration command and the manifest check.
- **What we had to write:** `EngineOutcome.LogTail` and `KomodoClient.LogOf` (every stage of the update with its output), the worker storing it redacted and cut (success and failure), `Deployment.LogTail` and `LogTailClearedAt` with their migration, `EnvironmentMaintenance` and the job `Environments.Maintenance` (weekdays 05:00 UTC), the setting, the endpoint that reads a log, and seven tests (the redaction, the cut, the failed case, the clearing by age and by the setting, running again, the tail kept after a destroy, a long gap worked off in pages, the endpoint with another tenant, the Komodo log).
- **Decisions:** redact first and cut after, as the rule for the failure summary says; the log is read with the `Read` permission since every secret is its name; a cleared tail is null and says when it was cleared.
- **Gaps:** the web does not show the log yet, M1 (orphans) and M2 (images and disk) need engine calls that Komodo's client does not have, and a log longer than the column loses its beginning.

## Entry 25: the web, the log of a deployment

- **What Eolent gave for free:** the typed client for the log endpoint, `useResource`, `ProblemAlert`, `useDate`, `Spinner` of the kit.
- **What we had to write:** `LogPanel` under the last deployment (a button that opens it; the log is read only then, so a page that nobody opens costs no log), the texts in English and Czech for the three cases (a log, a log cleared on a date, no log), and one test (read only when opened, the path ids, the cleared message).
- **Decisions:** the log is shown as plain text in a scrollable block, with the secrets already as their names (the server did that, PRD D5); the panel reloads when the deployment finishes, not on a timer.
- **Gaps:** the log of an older deployment (the list of deployments is not on the page), a search or download of the log, and following a log while a deployment builds.

## Entry 26: the environments module, the report on the engine (M1)

- **What Eolent gave for free:** the job that already runs every workday morning, the audited tenant-scoped entity with a version, the migration command and the manifest rewrite.
- **What we had to write:** `IEnvironmentEngine.ListAsync` and its Komodo form (`ListStacks`, `ListRepos`, the names that start with `by-`), the entity `EngineReport` (one row per tenant, replaced by each run) and its migration, `EnvironmentMaintenance.ReconcileAsync` (the two lists, an unreadable engine as a message), the endpoint and its permission, and seven tests (the inventory of Komodo, matching, an orphan stack and clone and nothing deleted, a missing deployed environment, an environment not yet deployed or wanted destroyed, an unreadable engine, the endpoint).
- **Decisions:** the name prefix is a constant of the service; an environment wanted destroyed still owns its names until its removal finishes, so a slow removal is not reported as an orphan; the report is a row, not a log, so an administrator reads the last one only.
- **Gaps:** no web screen for the report, no event when it is not empty, M2 (images, build cache, the disk) still needs engine calls, and the comparison does not look inside a stack for services.

## Entry 27: the web, the report on the engine

- **What Eolent gave for free:** a route and a menu entry gated by a permission (the entry shows only to a person who holds `Environments.EngineReport.Read`), the typed client, `useResource`, `RecordLink`.
- **What we had to write:** `EngineReportPage` (never made, the two lists with a link to the environment of each missing item, the engine's error), its route and menu entry, texts in English and Czech, and one test of the three cases.
- **Decisions:** a page of its own and not a section of the environments list, because it is for the person who looks after the engine and not for testers; the page only reads and says that nothing is deleted.
- **Gaps:** no history of reports (the API keeps the last one), no button to run the comparison now, no event when a report is not empty.

## Entry 28: the cleaning of the engine and the warning about its disk (M2)

- **What Eolent gave for free:** the daily job, the report row and its endpoint from entry 26, the settings module for the data mount, the migration command.
- **What we had to write:** `IEnvironmentEngine.PruneAsync` and `DisksAsync` (Komodo's `PruneImages`, `PruneBuildx`, `GetSystemStats`, written from its API source), `EnvironmentMaintenance.CleanEngineAsync` (prune, then measure, each part with its own message), the job now running three independent duties and keeping every failure, the columns of the report and their migration (the comparison time became nullable, with a `Down` that gives old rows a time), the disk and the warning in the endpoint, the section "Cleaning and disk" on the engine report page with its alert, texts in English and Czech, and tests (the Komodo calls, the 80 % edge, the choice of the disk, a failed prune, a failed measure, the shared row, the job with a failing duty, the page).
- **Decisions:** the measure comes after the prune so it shows what is left; "the data disk" is a setting with the largest disk as the fallback; the warning is a field of the report, since nothing consumes events yet.
- **Gaps:** no push of the warning, no history of the disk's use, and the prune removes all of the build cache (the next build is slower; a gentler policy would need Komodo to prune by age).

## Entry 29: the web, Start with other refs

- **What Eolent gave for free:** the Start operation already took a list of components (follow mode, entry 21), and the typed client had it.
- **What we had to write:** the redeploy form became `RefsForm` with a mode (`redeploy` or `start`), a second button "Start with other refs" on a stopped environment that opens it, the title and the success text of each mode, texts in English and Czech, and one test (the path and the body).
- **Decisions:** the plain Start stays as it was (one click, the refs of the last deployment resolved again); the form is the same as the redeploy's, so the rules of what can be chosen, the pin and the blank-branch guard are in one place.
- **Gaps:** a start that waits for a place shows its refs only after the deployment is stored.

## Entry 30: the preview with other refs

- **What Eolent gave for free:** the redeploy request type and its validator, the typed client, the form of entry 23.
- **What we had to write:** `EnvironmentService.PreviewAsync` with the components of a redeploy (the same validator and the same `ResolveAsync` as a redeploy, so the preview is what would be deployed), `POST /api/v1/environments/{id}/preview` (a read with a body: permission `Environments.Preview.Read`, nothing stored), the third mode `preview` of `RefsForm` that hands the chosen refs to the preview instead of a deployment, a button to go back to the preview of now, texts in English and Czech, and tests (a branch previewed equals the redeploy that follows, an invalid choice refused, the endpoint with another tenant and without the permission, the page).
- **Decisions:** the existing `GET` stays for the preview of now; the new operation is a `POST` only because it takes a body.
- **Gaps:** the page does not show what differs from the deployed rendering (a diff), and a preview with other refs is not kept: closing the preview and opening it again shows the preview of now.

## Entry 31: the web, the Templates screen

- **What Eolent gave for free:** the list, grid and detail pieces of the kit, the typed client for the operations of the Templates module (`If-Match`, `Idempotency-Key`), the confirmation dialog.
- **What we had to write:** `web/src/modules/templates/`: the list of templates, the form that creates one with its host-name pool (one name per line), the detail with its versions (the draft first), starting a draft (blank, from a text, or from a copy of a numbered version), editing the text of a draft with its errors and parsed components shown, Publish, Retire and Discard after a confirmation. Every button sits in an `Allowed` gate of the permission its operation needs; Publish is disabled while the text has errors or unsaved changes. Host names typed in the pool are lower-cased (PRD C1); a deactivated template offers no new draft.
- **Decisions:** a published or retired version shows its text read only; the screen needs no new backend operation.
- **Gaps:** no change of a template's name, description or pool (the PATCH is not used yet), no diff between two versions, and the errors are listed, not marked in the text.

## Entry 32: Eolent 0.2.0-alpha.10 and the web upgrade

- **What Eolent gave for free:** `build/eolent-update.sh` raised every place that names the version (`Directory.Packages.props`, `web/package.json`, `.mcp.json`, `eolent.json`) and the lock files; `eolent-web upgrade` moved the template of the web project to the new version and listed what it left alone.
- **What we had to write:** the one line of `web/package.json` the upgrade leaves for a hand merge (the `test` script now runs `scripts/check-screens.mjs --report` first), and `web/eolent-web.json`, which the upgrade writes so the next one needs no parameters.
- **Decisions:** the check of the screens runs with `--report` for now: the Environments, pull request and Templates screens still draw plain description lists and a few style attributes, and moving them to the parts of `@eolent/ui` (`ListPage`, `RecordSection`) is its own change. The platform screens (users, roles, audit) take the new layout with the version. No `FixedTenantId` in the configuration; the `Caddyfile` already left `/api/*` uncompressed.
- **Gaps:** 26 places to move to the parts of `@eolent/ui` (reported, not failed).

## Entry 33: the screens on the standard list and record parts of `@eolent/ui` and `@eolent/shell`

- **What Eolent gave for free:** `useListPage` (the title with its actions, the search, the grid with its column control and filters, Load more, the open record, the sort, filters and record in the address) and `RecordSection` (the record's name with its state as a badge, its actions, the fields as a read view, related parts, polling while the record moves), `DetailList`/`Detail`, and `scripts/check-screens.mjs`, which lists what still draws plain elements.
- **What we had to write:** the Pull requests, Templates and Environments screens were built by hand (`Page`, `useList`, `DataGrid`, a hand-written detail `Section`) and drew 26 plain `<dl>`, `<pre style>` and similar elements. They are `useListPage` and `RecordSection` now. What does not fit the kit's parts stays our own code built from `@eolent/ui` parts: the New environment and New template forms (dialogs), the versions of a template with the draft editor (a related part), the refs forms, the log tail, the preview and the engine report (`Preformatted`, a read-only mono `Textarea`, for the texts that keep their line breaks).
- **Decisions:** the pull request list filters by state and project in the column filters and no longer starts at "open": without a state it shows every state (the grid's "Any"). Stop and Start are header actions of an environment; Redeploy, Start with other refs, Preview and Extend need local state and are related parts under the fields; Destroy is a header action with its question (an outline button: `remove` closes the record, and Destroy keeps it open to show the state). An environment that is creating, building or moving to stopped or destroyed is read again every three seconds. The `test` script of `web/` runs `check-screens.mjs` without `--report`: a plain description list or table, or a style or class attribute, in a screen fails `npm test` (the check does not look for a plain `<pre>`; the screens use `Preformatted` for such texts by convention).
- **Gaps:** the screens were checked by the tests and the build, not in a browser against a running host. A record's derived texts (template, expiry, queue) are made when it is loaded, so a change of language while it is open shows the old language until it is reopened. A failed Extend shows its error in the Extend part, not as a toast.

## Entry 34: the web, the Code hosts screen

- **What Eolent gave for free:** the grid, detail list and form parts of the kit, the typed client, `WithQueryParameter` to declare a query the handler reads itself.
- **What we had to write:** `web/src/modules/sources/codehosts.tsx`: the list of code hosts, the form that connects one (name, address, user name, password or token), and the detail: state and credential, Test the connection, Poll now, switch polling off or on, a change form that sends only what was typed (and warns that a new address or user name clears the credential), the projects of the host with Follow and Stop following, and the repositories the host offers (a page at a time) with Add. Each button is gated by the permission of its operation.
- **Decisions:** the password is typed once and never shown again (the API never returns it). `start` and `hostKey` of the repositories operation are now declared in the API description (`WithQueryParameter`), so the client sends `start` typed; the description was regenerated: the committed one was stale before this change (the generator run on `main` and on this branch differ only by these two parameters), which is why the diff of `web/openapi/v1.json` is larger than the change.
- **Gaps:** the screen uses the grid and detail parts, not the `ListPage` and `RecordSection` parts that entry 33 moved the other screens to; no filter by `hostKey` in the discovery list; all the projects of the host are read, a page of 100 at a time; has no deactivate button yet.

## Entry 35: the test of the engine connection (M4)

- **What Eolent gave for free:** `EolentOperation` with the permission and manifest check, the typed client, `useChange` on the web.
- **What we had to write:** `EnvironmentMaintenance.TestEngineAsync` (one read-only question to the engine, the disks of its server, which also proves the configured server name), `POST /api/v1/environment-engine/test-connection` with the new permission `Environments.EngineReport.Test`, and the button "Test the engine connection" on the engine report page. The answer is `success` with a disk count, or a stable error code and never the engine's text; an `EngineException` is an answer, any other failure is not hidden.
- **Decisions:** the settings of the connection (`Environments.Komodo.*`, the secret write-only) stay on the platform Settings screen, so there is no screen of our own for them; the test is a read the person asks for, so the worker is still the only code that deploys, stops and removes. The migration is not needed (no entity changed).
- **Gaps:** the test does not check that Komodo can clone from the git provider or that the git account is right (a deploy shows that); no history of tests.

## Entry 36: the disk warning as an event (M5)

- **What Eolent gave for free:** the outbox (an event is saved with the change that causes it) and the webhooks module that delivers events to subscriptions, with its own screen: a person who wants the warning in a chat or a mailbox subscribes there, so this module needs no channel of its own.
- **What we had to write:** `environments.engine.disk-warning` (manifest, `EnvironmentsEvents`, `EngineDiskWarningData`), published by `EnvironmentMaintenance.CleanEngineAsync` when the measure is over 80 % and the report's previous measure was not. `EnvironmentMaintenance` takes the outbox.
- **Decisions:** one event when the disk crosses the line, not one a day while it stays over (the report page shows that); a night the disk cannot be read keeps no measure, so the next over-the-line measure sends again. A repeat is better than a missed warning. The data holds the mount, the gigabytes and the percent, nothing else.
- **Gaps:** no event for a non-empty engine report (stacks only in the engine, records only in the records) or for a failed cleaning; no reminder while the disk stays full.

## Entry 37: the web, editing a template

- **What Eolent gave for free:** the `update` of `RecordSection` (Edit turns the read view into a form, sends the merge patch of the changed fields, shows field errors), the typed PATCH operation of the Templates module that was already there.
- **What we had to write:** `update` on the template record: the name, the description and the host-name pool (one name per line, lower-cased as when creating, sent only when it was changed because a pool is replaced as a whole), gated by `Templates.Templates.Update`; `If-Match` carries the version of the record.
- **Decisions:** no backend change. An emptied description is sent as `null`; an emptied pool as an empty list, and the server decides whether that is allowed.
- **Gaps:** the screen does not warn that a smaller pool cannot free a name that a running environment uses (the server refuses it, and the refusal is shown); projects still have no edit screen of their own.

## Entry 38: the web, rename and deactivate a project

- **What Eolent gave for free:** the PATCH and deactivate/reactivate operations of the Sources module (already there), the confirmation dialog, `Allowed`.
- **What we had to write:** on each project line of the Code hosts screen: Rename (an inline form; the name is limited to 255 like the validator), Deactivate (after a confirmation) and Reactivate. A deactivated project shows as such and offers only Reactivate, because it cannot be followed or renamed (PRD P4). Rename and Follow need `Sources.Projects.Update`, Deactivate and Reactivate `Sources.Projects.Deactivate`; the record version goes in `If-Match`.
- **Decisions:** no backend change; a deactivated project stays in the list of its host so it can be brought back.
- **Gaps:** the confirmation does not say which templates use the project (the server refuses to publish against a deactivated one); the project lines are still a plain list, not a grid.

## Entry 39: events for engine differences and a failed cleaning (M6)

- **What Eolent gave for free:** the outbox and the platform webhooks (as for the disk warning, entry 36).
- **What we had to write:** `environments.engine.differences` (counts) and `environments.engine.cleaning-failed` (part `prune` or `disk`), published by `ReconcileAsync` and `CleanEngineAsync` on the change from none to some, with the manifest events, data records, PRD M6 and two tests.
- **Decisions:** one event when a state begins, as for the disk; no names and no engine text in the data (the report page has them behind its permission).
- **Gaps:** no reminder while a state lasts; an engine that cannot be read for a night makes the differences announce again afterwards.

## Entry 40: the environments module, keep running without an expiry

- **What Eolent gave for free:** a permission of its own from one line of the manifest (the administrator role holds it at once), `If-Match` and the ETag, the outbox for the two events, the generated client, `Allowed` in the form and the permission of a related part.
- **What we had to write:** `keep` and `release` (PRD E9), `keepReason` on create, four columns and a check constraint, one line in the worker's expiry step, the response without an expiry while an environment is kept, and the switch on the record and in the form.
- **Decisions:** a separate mark and not a far-away date, so a screen can say why and since when, and the longest life stays as it is for everyone else. A permission of its own, because a kept environment takes a place of the running limit from everyone. The grace period after a release counts from the release (`releasedAt`), and the real time of the stop is not changed.
- **Gaps:** the list does not mark kept environments, and the screen shows since when and why but not who (`keptBy` is an id; the API and the audit trail have it). Nothing reminds anyone that a kept environment may no longer be needed.

## Entry 41: the web, Code hosts on the list page and the record section

- **What Eolent gave for free:** `useListPage` (sorting by the declared columns, paging, the open record in the address), `RecordSection` (state badge, actions, Edit as a form in place, a write-only secret field, related parts) and the dialog for creating.
- **What we had to write:** the page moved from a grid with its own detail to `useListPage` and `RecordSection`: the connect form in a dialog; Test the connection, Poll now, Switch polling off or on as record actions (the answer of a test or a poll is shown as a message above the record); the change form as `update` (name, address, user name, and the password as a secret field, sent only when typed); the projects and the repositories the host offers as a related part.
- **Decisions:** no backend change. The warning that a new address or user name clears the credential is now the help text of the password field, shown whenever the form is open, not only after the address was changed. Edit replaces the old Change button.
- **Gaps:** the project lines are still a plain list, not a grid; the answer of a test or a poll is not a toast.

## Entry 42: the release of the host image

- **What Eolent gave for free:** nothing for the registry; the host's `Dockerfile` and the deployment kit (entry 2) already build the image that CI starts and migrates.
- **What we had to write:** `.github/workflows/release-image.yml`: on a tag `host-v<version>` the build job checks the version against the alpha gate, builds the image and keeps it as an artifact; the publish job, behind the same two switches as the package release (`PUBLISH_ENABLED` and the approval of the `release` environment), checks that CI is green and the commit is on the default branch, pushes that very image to the GitHub container registry and attests its origin. `docs/releasing.md` says how to release it.
- **Decisions:** only the host image is published; the web image bakes the sign-in settings of an installation, so each installation builds its own. No third-party action (the push is `docker push` with the job's token), so nothing new to pin. The first push makes a private package: making it public is one click of the maintainer.
- **Gaps:** the workflow has not run yet (it needs a tag and the switches, which are the maintainer's); no multi-architecture image (amd64 only); no SBOM beyond the provenance attestation.

## Entry 43: the web, the expiry in the list of environments

- **What Eolent gave for free:** the declared columns of the list page; the expiry, the workdays left and the kept state already come with every row of the list.
- **What we had to write:** a column "Stops on" in the list of environments: the day and the workdays left for a running environment, "No expiry" for a kept one (since when and why stay in the record), nothing for a destroyed one; a test and the two words in both languages.
- **Decisions:** no backend change and no sort or filter by expiry (the declared sortable list is the API's to extend); the grid says only "No expiry", the reason is in the record.
- **Gaps:** nothing marks a kept environment that may no longer be needed (the earlier gap, entry 40); no filter for the kept ones.

## Entry 44: the host builder

- **What Eolent gave for free:** `AddEolent(modules => ...)` and the `MapEolent<Module>` convention; the architecture rules, which treat a project that composes modules as a host.
- **What we had to write:** the project `Branchyard.Hosting` with two extension methods: `modules.AddBranchyard()` (adds the sources, templates and environments modules) and `app.MapBranchyard()` (maps their endpoints). `Branchyard.Host` uses them, so its `Program.cs` no longer names the modules, and a host that composes Branchyard with an add-on is the platform modules, `AddBranchyard()`, the add-on's module, and the matching maps. The architecture test lists the project as a host.
- **Decisions:** the platform modules (identity, audit, localization, jobs, settings), tenancy, authorization, the data context and the migrations stay in the application: they are the application's own in every Eolent host, and the migrations belong to it. The project is not packed yet: publishing it needs the three module packages under it (each layer project is a package then), which is the next step of the release work and the maintainer's decision about the package names.
- **Gaps:** not a package; no template for a composed host; the web side (the React pieces an add-on's screens need) is still to publish.

## Fix: every environment with a one-time step showed as degraded

A one-time step (a migration, a seed) exits when it is done, and Komodo counts a stack whose containers are partly running and partly exited as unhealthy, which Branchyard shows as degraded. So every environment with such a step looked broken while it ran fine. The engine now gives Komodo the one-time steps as the stack's ignored services, which leaves them out of the stack's state; Komodo's own documentation describes exactly this case. Ignoring them must not hide a step that failed, and one that nothing waits for would leave the rest running; so when Komodo says running, the engine also reads the containers of the one-time steps and reports degraded if one exited with a code other than 0. The change takes effect at an environment's next deployment.

## Fix: a template's version text was hidden until Open was clicked

The detail page of a template listed its versions and showed the text (the compose file) of a version only after a click on Open, so a first look found a name and an id and nothing else. The page now opens the draft, or else the published version, when it loads; Open on the open version closes it, and Open on another switches to it.

The text of a version was also drawn in a box about five lines high, too small to read a compose file in. The `CodeBlock` asks for up to 14 rows in the preview and 20 to 40 in the dialog, but the kit's `mono` `Textarea` has a fixed height (`h-24`) that wins over `rows`, and a screen may not set a class or style: the box only gets taller when the kit's `Textarea` honours `rows` (eolent-react plan `code-block.md`, step C1a, then a release and a version raise here).

The versions of a template are now a table (version, state, errors, created, published, and a button that opens or closes the text) in place of a list of sentences, and the "Start a draft" button no longer stretches over the whole width, nor does the copy choice.

The text of a version is now a `CodeBlock` (`web/src/modules/templates/code-block.tsx`), the way a chat shows a snippet: a read-only preview of its first lines on the page, **Expand** opens the whole text in a large dialog (edited there while the version is a draft, read-only otherwise), and **Copy** puts it on the clipboard. Its words are passed in, so the component belongs to no module's messages: it is written to move into `@eolent/ui` (a proposal for eolent-react follows), after which this copy is replaced by the kit's.

Eolent is raised to 0.2.0-alpha.12 (`build/eolent-update.sh`), which brings the kit's own `CodeBlock` and a `mono` `Textarea` that honours `rows`. The local copy (`web/src/modules/templates/code-block.tsx`) is deleted and the template page imports `CodeBlock` from `@eolent/ui`; the words still come from `templates.codeBlock.*`. With it the text of a version has a preview of up to 14 rows and the dialog 20 to 40.
