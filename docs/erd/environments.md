# ERD: Environments

- **Module:** `environments`, tenant-scoped (every table has a `tenantId`; in the single-tenant deployment it always holds the built-in tenant)
- **PRD:** [Environments](../prd/environments.md). Requirement ids (E2, D1 and so on) refer to it.
- **Status:** Draft
- **Date:** 2026-12-09

## 1. Diagram

```mermaid
erDiagram
    Environment ||--o{ Slot : has
    Environment ||--o{ Deployment : "attempts"
    Environment ||--o{ EnvironmentSecret : "needs"
    Deployment ||--o{ DeploymentSlot : "used"
```

References to other modules are plain columns with no foreign key (ADR 0009): `templateId` and `templateVersionId` point into `templates`, `projectId` and `pullRequestId` into `sources`. Everything a running environment depends on is copied into this module's rows (snapshots), so nothing here needs those modules to be reachable to be shown.

## 2. Conventions of every table

| Column | Type | Meaning |
|---|---|---|
| `id` | uuid | Primary key, time-ordered (version 7) |
| `tenantId` | uuid | The tenant. Part of every unique index. Every query filters by it |
| `createdAt`, `updatedAt` | timestamp (UTC) | Maintained by the platform |
| `version` | text | Concurrency token (X1): the stale-version check of the `If-Match` precondition compares it. On Environment, Slot and Deployment |

Every table has a unique key `(tenantId, id)`, and every foreign key between tables of this module includes `tenantId`; the keys below are written without it for readability. Comparison keys (`nameKey`) are computed by the application and stored.

**Idempotency (X1).** Repeating a create or a deployment request with the same idempotency key returns the first result. The keys and the stored first results are kept by the Eolent platform's idempotency support (as in the other Eolent modules), not by a table of this module, as in the Parties module of Eolent (its [PRD](https://github.com/eolent/eolent/blob/main/docs/prd/parties.md) requirement X2 has no table in its [ERD](https://github.com/eolent/eolent/blob/main/docs/erd/parties.md) either); their retention is the platform's setting (to verify when the skeleton is generated). This module only has to make its operations repeat-safe: a repeated create does not take a second host name, and a repeated deployment request does not queue a second deployment.

## 3. Settings, not tables

The **limits** are settings of the Eolent settings module, not rows: `maxRunning` (1; the setting `Environments.MaxRunning`, and `Environments.MaxEnvironments`, 10, limits all that exist), `maxConcurrentBuilds` (1), `defaultExpiryWorkdays` (3), `maxExpiryWorkdays` (10), `destroyGraceWorkdays` (3), `syncIntervalSeconds` (60), `diskAlertPercent` (80), `logRetentionDays` (7). The engine's address and credential are a setting and a secret setting.

## 4. Tables

Every table below also has the columns of section 2 (`id`, `tenantId`, `createdAt`, `updatedAt`, and `version` where section 2 says so); only the other columns are listed.

### Environment

| Column | Type | Null | Notes |
|---|---|---|---|
| `name` | text(100) | no | Chosen by the person |
| `nameKey` | text(100) | no | Comparison key of `name` |
| `hostName` | text(20) | no | From the template's pool (E2); decides the addresses (E7) |
| `templateId` | uuid | no | `templates` template. No foreign key |
| `templateVersionId` | uuid | no | The `templates` version it runs now (changed by E8). No foreign key |
| `templateName` | text(100) | no | Snapshot |
| `templateVersionNumber` | int | no | Snapshot of the version it runs now (E8 changes it) |
| `createdFromVersionNumber` | int | no | The version number it was created from; equal to `templateVersionNumber` until it is moved (E8) |
| `ownerSubject` | text(200) | no | The identity's subject of the owner (E3) |
| `ownerName` | text(200) | no | The owner's display name when created. **Sensitive property** (not in events) |
| `wantedState` | text | no | `running`, `stopped` or `destroyed` |
| `observedState` | text | no | `unknown`, `creating`, `running`, `degraded`, `stopped`, `failed` or `destroyed` |
| `observedAt` | timestamp | yes | When the engine last answered |
| `observationNote` | text(500) | yes | A difference between the record and the engine, shown to the user. Engine-derived text: secret values are replaced by the secret's name before it is stored (D5) |
| `expiresAt` | timestamp | no | E5. Means nothing while `keptAt` is set |
| `keptAt` | timestamp | yes | Since when it is kept without an expiry (E9), not moved by keeping it again; null for one that expires |
| `keptBy` | text(200) | yes | The principal id of the person who keeps it (the last one to keep it) |
| `keptReason` | text(200) | yes | Why |
| `releasedAt` | timestamp | yes | When it last stopped being kept; the grace period counts from it when it is later than `stoppedAt` |
| `stoppedAt` | timestamp | yes | When it was last stopped; the grace period counts from it |
| `destroyAt` | timestamp | yes | Computed from the later of `stoppedAt` and `releasedAt`, and the grace period; null while it is kept |
| `destroyedAt` | timestamp | yes | Set when the removal is **finished** (stack, clones, database and login gone); the name and the host name are held until then |
| `definitionSnapshot` | text (unbounded) | no | The normalised definition of the template version it runs now (components, build and wiring, database, as `templates` returns it), copied when the environment is created and again when it is moved (E8). Rendering uses this copy, so a retired version is not needed |
| `definitionDigest` | text(64) | no | SHA-256 of `definitionSnapshot` |
| `databaseName` | text(100) | yes | Resolved database name (D6) |
| `databaseLogin` | text(100) | yes | The **name** of the environment's own login: an identifier, not a secret (derived from the host name). Its password is a secret in `EnvironmentSecret` (D5) |
| `engineStackName` | text(100) | yes | The engine's name for the environment's running files |

Constraints: `wantedState` and `observedState` in their sets; `destroyedAt` is not null only when `wantedState` is `destroyed` (it is null while the removal is still running); `destroyAt` is null unless `wantedState` is `stopped`; `keptAt`, `keptBy` and `keptReason` are all null or all set.
Indexes: unique `(tenantId, nameKey)` where `destroyedAt is null` (E2); unique `(tenantId, hostName)` where `destroyedAt is null` (E2); `(tenantId, wantedState, expiresAt)` for the expiry job; `(tenantId, wantedState, destroyAt)` for the destroy job.

### Slot

| Column | Type | Null | Notes |
|---|---|---|---|
| `environmentId` | uuid | no | Foreign key to Environment |
| `componentName` | text(30) | no | Of the template version |
| `position` | int | no | Start order |
| `refKind` | text | no | `defaultBranch`, `branch` or `pullRequest` (L2) |
| `follow` | bool | no | True only for a pull request that follows its head (L4) |
| `projectId` | uuid | no | `sources` project. No foreign key |
| `projectKey` | text(400) | no | Snapshot, `hostKey/repoKey` |
| `cloneUrl` | text(500) | no | Snapshot |
| `branch` | text(255) | no | Snapshot |
| `commit` | text(64) | no | Snapshot: the commit the slot wants |
| `pullRequestId` | uuid | yes | `sources` pull request. No foreign key |
| `pullRequestNumber` | int | yes | Snapshot |
| `pullRequestTitle` | text(500) | yes | Snapshot |
| `deployedCommit` | text(64) | yes | The commit last deployed successfully |
| `engineRepoName` | text(100) | yes | The engine's name for this slot's clone |

Constraints: `refKind` in its set; `pullRequestId` and `pullRequestNumber` are not null exactly when `refKind` is `pullRequest`; `follow` is false unless `refKind` is `pullRequest`.
Indexes: unique `(tenantId, environmentId, componentName)` (L1); `(tenantId, pullRequestId)` where not null, for the lookup of K1 and for the follow job.

### Deployment

| Column | Type | Null | Notes |
|---|---|---|---|
| `environmentId` | uuid | no | Foreign key to Environment |
| `sequence` | int | no | 1, 2, ... per environment |
| `reason` | text | no | `create`, `setSlot`, `follow`, `start`, `redeploy`, `upgrade` (E8) |
| `requestedBySubject` | text(200) | yes | Null when requested by a job |
| `state` | text | no | `queued`, `building`, `starting`, `succeeded`, `failed`, `cancelled` or `superseded` (D2) |
| `requestedAt` | timestamp | no | The queue is ordered by it (D7, D8) |
| `waitingFor` | text | yes | While `state` is `queued`: `capacity` (waiting for a place among the running environments, D7) or `build` (waiting for a build slot, D8) |
| `startedAt` | timestamp | yes | |
| `finishedAt` | timestamp | yes | |
| `failureCode` | text(100) | yes | Stable code |
| `failureSummary` | text(500) | yes | The engine's error text, with every secret value replaced by the secret's name before it is stored (D5) |
| `engineUpdateId` | text(100) | yes | The engine's record of this run |
| `logTail` | text(64000) | yes | Cleared (null) 7 days after `finishedAt` by the job of M3 (the setting `logRetentionDays`). The end of the log, with every secret value of the environment replaced by the secret's name **before it is stored** (D5), kept after destroy (D2) |
| `logTailClearedAt` | timestamp | yes | Set when the job of M3 cleared `logTail` |
| `composeText` | text(200000) | yes | The rendering with secrets replaced by placeholders (D5) |
| `composeDigest` | text(64) | yes | SHA-256 of `composeText` |

Constraints: `state` and `reason` in their sets; `waitingFor` is not null exactly when `state` is `queued`, and is `capacity` or `build`; `finishedAt` is not null exactly when `state` is `succeeded`, `failed`, `cancelled` or `superseded`; `failureCode` only when `state` is `failed`.
Indexes: unique `(tenantId, environmentId, sequence)`; unique `(tenantId, environmentId)` where `state in ('building','starting')` (D1: one running); unique `(tenantId, environmentId)` where `state = 'queued'` (D1: one waiting); `(tenantId, state, waitingFor, requestedAt)` for the queue of D7 and D8. **The queue has one source of truth, the queued deployments**; an environment that waits for capacity is one whose queued deployment has `waitingFor` `capacity`, and its position is its rank by `requestedAt` among those.

### DeploymentSlot

The commits a deployment used (D2).

| Column | Type | Null | Notes |
|---|---|---|---|
| `deploymentId` | uuid | no | Foreign key to Deployment |
| `componentName` | text(30) | no | |
| `projectKey` | text(400) | no | |
| `branch` | text(255) | no | |
| `commit` | text(64) | no | |
| `pullRequestNumber` | int | yes | |

Indexes: unique `(tenantId, deploymentId, componentName)`.

### EngineReport

One row per tenant, replaced by each run of the maintenance job (PRD M1). It is a report, not a record of the environments: nothing refers to it.

| Column | Type | Null | Notes |
|---|---|---|---|
| `id`, `tenantId`, `version`, `createdAt`, `updatedAt` | | | Conventions of section 2. `tenantId` is unique: one report per tenant |
| `ranAt` | timestamp | yes | When the comparison ran; null while only the cleaning has run |
| `prunedAt` | timestamp | yes | When the engine last pruned unused images and the build cache successfully (PRD M2) |
| `pruneError` | text(4000) | yes | Why the last prune failed |
| `diskMount` | text(200) | yes | The mount point of the data disk that was measured |
| `diskUsedGb`, `diskTotalGb` | double | yes | Its use and size in GB; the share in use and the warning (over 80 %) are computed |
| `diskError` | text(4000) | yes | Why the disk could not be measured |
| `engineError` | text(4000) | yes | Why the engine could not be read (an engine error: unreachable, refused, an answer that is not a list); then both lists are empty. Any other failure fails the job run and the row keeps the previous run (`ranAt` shows it) |
| `onlyInEngineJson` | text | no | JSON array of `{kind, name}`: stacks and clones under Branchyard's names that no living environment owns |
| `onlyInRecordsJson` | text | no | JSON array of `{kind, name, environmentId}`: the stack and the build clones of a deployed, living environment that the engine lacks |

### EnvironmentSecret

The secrets an environment owns. The value is an **encrypted column**, written with the platform's secret mechanism (ADR 0020), write-only: no API or lookup returns it, and only the module's deployment step decrypts it, to put it into the files it hands to the engine. (A secret setting is one value per declared name, so it cannot hold a value per environment.)

| Column | Type | Null | Notes |
|---|---|---|---|
| `environmentId` | uuid | no | Foreign key to Environment |
| `name` | text(100) | no | The template's secret name |
| `valueEncrypted` | bytea / varbinary | yes | The value, encrypted. Null after the environment is destroyed |
| `valueDeletedAt` | timestamp | yes | Set when the environment is destroyed and `valueEncrypted` is cleared; the row stays |

Indexes: unique `(tenantId, environmentId, name)`.

## 5. What the database enforces, and what it cannot

**Transitions against the place rule** (the fixed list the contract tests target; "place" means the definition below):

| Event | `wantedState` | Queued deployment | Holds a place? |
|---|---|---|---|
| Create, a place is free | `running` | none | yes, from the grant |
| Create or start, no place free | `running` | one, `waitingFor` `capacity` | **no** until the queue grants it |
| Grant from the queue | `running` | the deployment leaves `queued` | yes |
| Slot change or follow while a start waits | `running` | **unchanged** (a capacity wait is never replaced); the slot only records the wish | no |
| Slot change or follow while stopped | `stopped` | none | no (L5) |
| Slot change or follow while running | `running` | may replace a waiting non-capacity deployment, never a capacity wait | yes, unchanged |
| Stop requested | `stopped` | none | **yes** until the engine confirms (`observedState` `stopped`) |
| Engine confirms stop | `stopped` | none | no |
| Destroy requested | `destroyed` | none | yes until the engine confirms removal |
| First deployment of a new environment fails | `stopped` (by the system) | none | yes until the engine confirms the stop, then no |
| Replacing a waiting deployment (not a capacity wait) | unchanged | old `superseded` first, new inserted second | unchanged |

The database enforces: the one name and one host name per living environment (E2), one running and one waiting deployment per environment (D1), one slot per component (L1), the shape of a slot and a deployment's final states. It cannot enforce:

- **The running limit and the build limit (D7, D8, X2).** They count rows across the table. **The one definition of "holds a place"** (the PRD and the tests refer to this paragraph and do not restate it): an environment **holds a place** when **either** (1) its `wantedState` is `running` and it has no deployment that is `queued` with `waitingFor` `capacity`, **or** (2) its `wantedState` is `stopped` or `destroyed` and the engine has **not yet confirmed** it (`observedState` is not `stopped` or `destroyed`), because its containers may still run. Nothing else holds a place. So the observed state can only **keep** a place a moment longer, never grant one: a lagging engine delays the next start, and cannot allow more containers than the limit. A failed environment holds its place until it is stopped or destroyed; the **system stops an environment whose first deployment failed** (PRD D3), which releases the place once the engine confirms. A deployment holds a **build slot** while its `state` is `building`; the limit of D8 counts those, and a deployment moves from `queued` to `building` **under the same tenant-wide lock** below, so two deployments cannot take the last build slot together. **Every writer that can take a place (a create, a start, a grant from the queue) first takes one lock that all of them share: a tenant-wide advisory lock, `pg_advisory_xact_lock` on PostgreSQL and `sp_getapplock` on SQL Server (the data layer's lock service, to verify when the skeleton is generated), held to the end of its transaction.** It then counts the places by the definition above and decides, inside that transaction. A lock on "the rows that count" would miss a starter that holds no place yet, so the lock is on the tenant, not on rows. A contract test runs two writers that must not both pass. A request that only lowers the count (a stop, a destroy) does not need the lock.
- **That a pull request is not from a fork or still open (L3),** that a template version is published (E1), that a repository is still active: these are answers of other modules, checked in the domain layer at the moment of the change and stored as snapshots.
- **That the engine's state matches (E4):** the observed columns are set from the engine's answers by the sync job and shown, never trusted as the record of what should exist.

## 6. Lookups and the contract

| Lookup | Served by |
|---|---|
| Get by id, list (filter by state, owner, template) | primary key; `(tenantId, wantedState, expiresAt)`; owner and template scans over a small table |
| Environments that have a slot on given pull requests (K1) | `(tenantId, pullRequestId)` on Slot, joined to Environment; destroyed ones are left out |
| Expiring, to destroy, to follow | the three indexes above and `(tenantId, pullRequestId)` |
| The queue | `(tenantId, state, waitingFor, requestedAt)` on Deployment |
| Free host names of a template | the template's pool (from `templates`) minus the host names of living environments |

## 7. Notes for the implementations

- **Destroyed environments are kept** (history, audit), with their name and host name released, through the partial unique indexes on `destroyedAt`, only after the removal has finished. Their deployments, slots and log tails are kept; the secret **values** are cleared when the environment is destroyed (`valueEncrypted` set to null) and the `EnvironmentSecret` rows are kept with `valueDeletedAt` set, so the audit trail still knows which secrets existed, never their values.
- **Never trust the engine for secrets:** the engine receives the real rendering inside its stack; Branchyard keeps only the placeholder version.
- **Replacing the waiting deployment (D1).** In one transaction the old queued row is first set to `superseded` and the new one is inserted second; in the other order the unique index on the waiting deployment would refuse the insert.
- **Redaction of engine output (D5).** The engine's log and its error texts can echo a generated password, the database password or a token (a database container's start-up, a failed migration). Before `logTail`, `failureSummary` and `observationNote` are stored, every value of the environment's secrets is replaced by the secret's name, **in each form the value can take in that output**: as it is, percent-encoded (a connection URL), base64 and hex encoded, and escaped for JSON or a shell. To keep this small, **generated secrets are made of letters and digits only** (at least 32 of them), so percent-encoding, JSON and shell escaping leave them unchanged; base64 and hex are replaced as listed. The replacement works on the **whole text**, and a live log stream keeps a window as long as the longest secret form, so a secret split between two chunks is still found. A test feeds each secret in each of these forms, and one split across two chunks, and checks the stored columns and a live read. **Redaction comes first, then the cut to the column's length (64,000 characters for `logTail`)**: the tail is taken from the already redacted text, so a secret that the cut would have split in two cannot leave a readable half behind.
- **PostgreSQL** is the deployment database; the module uses the portable subset (filtered unique indexes exist in both products).
- **Events and audit** are written through the platform's outbox in the same transaction as the change; the module has no event table.
