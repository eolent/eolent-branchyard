# ERD: Sources

- **Module:** `sources`, tenant-scoped (every table has a `tenantId`; in the single-tenant deployment it always holds the built-in tenant)
- **PRD:** [Sources](../prd/sources.md). Requirement ids (S2, R3 and so on) refer to it.
- **Status:** Draft
- **Date:** 2026-12-09

## 1. Diagram

```mermaid
erDiagram
    Source ||--o{ Project : offers
    Project ||--o{ PullRequest : has
```

Nothing in this module has a foreign key to another module, and no other module has one to this module (ADR 0009). The credential of a source is a column of the `Source` row, **encrypted** by the platform's secret mechanism, write-only: no API returns it, and the only lookup that selects it is the clone credential lookup of PRD K6 (S1, K4).

## 2. Conventions of every table

| Column | Type | Meaning |
|---|---|---|
| `id` | uuid | Primary key, time-ordered (version 7) |
| `tenantId` | uuid | The tenant. Part of every unique index. Every query filters by it |
| `createdAt`, `updatedAt` | timestamp (UTC) | Maintained by the platform |
| `version` | text | Concurrency token (X1) |

There is no `legacyId`: nothing is migrated into this module.

**Tenant boundary in the keys.** Every table has a unique key `(tenantId, id)`, and every foreign key between tables of this module includes `tenantId` (for example `(tenantId, sourceId)` references `Source(tenantId, id)`). The foreign keys below are written without it for readability; the implementation adds it.

**Comparison keys** (`nameKey`, `baseUrlKey`, `hostKey`, `repoKey`) are computed by the application (lower case, trimmed, trailing slash removed) and stored, so the unique rules do not depend on the collation of the database.

## 3. Tables

### Source

| Column | Type | Null | Notes |
|---|---|---|---|
| `kind` | text | no | `bitbucketServer` (v1), later `github` |
| `name` | text(100) | no | Display name |
| `nameKey` | text(100) | no | Comparison key of `name` |
| `baseUrl` | text(500) | no | Absolute address of the host, without a trailing slash. `https` only, unless the installation's setting allows `http` (PRD S1); checked by the application, not by the database. A change of it clears `credentialEncrypted` (PRD S6) |
| `baseUrlKey` | text(500) | no | Comparison key of `baseUrl` |
| `authScheme` | text | no | `basic` in v1; `bearer` is reserved for a server that has tokens (H3) |
| `username` | text(200) | yes | The user name of `basic`; an identifier, not a secret. Null for `bearer` |
| `serverVersion` | text(50) | yes | The host's version as the last connection test (S3) reported it (H6). Information, never trusted for logic beyond choosing how to read answers |
| `credentialEncrypted` | text | yes | The password, protected by the platform's secret mechanism (S1): the kernel's record-secret protector under a purpose that names the module, the entity, the property and this row's id (Eolent ADR 0026), stored as the protector's text. In the code the column is the property `Password` of `Source`, because the generator and the re-encryption registry name a secret by a property whose name ends in `Password`. Null only while `status` is `needsCredential` (cleared by a change of the address or the user name, PRD S6) or `deactivated` (a source deactivated while it was in `needsCredential` keeps no credential); the source is not polled while it is null. Written by create and by replacing the credential, never returned by an API or by any lookup other than the clone credential lookup (PRD K6); read only by the code host client when it makes a call and by the clone credential lookup when it answers (PRD K6). Because K6 hands this password to a consumer that clones, **the account of a source should be one that can only read** at the code host; Branchyard cannot check that, so the installation's documentation says it |
| `credentialSetAt` | timestamp | no | When the credential was last set; shown to the administrator, so they can see whether it is old (the value never is) |
| `status` | text | no | `active`, `needsCredential` (the credential was cleared by a change of the address or the user name, S6; the source is not polled) or `deactivated` |
| `lastPolledAt` | timestamp | yes | Start of the last poll of this source, by the schedule or by a refresh. R7 refuses a refresh within ten seconds of it |
| `lastPollStatus` | text | no | `never`, `ok` or `failed` |
| `lastPollError` | text(500) | yes | One of the stable names of H5, with a short text built from it, never the host's own text and never the credential (S5). **A rule of the application, not of the database** (a database cannot check the contents of a text) |
| `consecutiveFailures` | int | no | Polls failed in a row; 0 after a success |

Constraints: `kind`, `status` and `lastPollStatus` in their sets; `authScheme` in its set; `username` is not null exactly when `authScheme` is `basic`; `lastPollError` is null unless `lastPollStatus` is `failed`; `consecutiveFailures` >= 0; `credentialEncrypted` is null only when `status` is `needsCredential` or `deactivated`, and is not null when `status` is `active`. Reactivating a deactivated source whose credential is null sets `needsCredential`, not `active` (a rule of the application).
Indexes: unique `(tenantId, nameKey)` and unique `(tenantId, kind, baseUrlKey)` (S2).

### Project

| Column | Type | Null | Notes |
|---|---|---|---|
| `sourceId` | uuid | no | Foreign key to Source |
| `hostKey` | text(200) | no | The host's grouping key (the project key of Bitbucket Server, the owner of GitHub), stored lower case |
| `repoKey` | text(200) | no | The host's repository name or slug, lower case |
| `name` | text(255) | no | Display name |
| `defaultBranch` | text(255) | yes | Refreshed by the poll (P2) |
| `cloneUrl` | text(500) | no | The address the container engine clones from |
| `webUrl` | text(500) | yes | The address a person opens |
| `isFollowed` | bool | no | Polled only when true and active (P3) |
| `status` | text | no | `active` or `deactivated` |
| `lastPolledAt` | timestamp | yes | |
| `lastPollStatus` | text | no | `never`, `ok` or `failed` |
| `lastPollError` | text(500) | yes | As on Source |

Constraints: `status` and `lastPollStatus` in their sets; `isFollowed` is false when `status` is `deactivated` (P4). The unique index below uses the lower-cased `hostKey` and `repoKey` (stored that way), which is what P1 means by "the same repository"; `name` is not unique.
Indexes: unique `(tenantId, sourceId, hostKey, repoKey)` (P1); `(tenantId, hostKey, repoKey)` for resolving by key without a source (K5); `(tenantId, sourceId, isFollowed)` for the poll.

### PullRequest

| Column | Type | Null | Notes |
|---|---|---|---|
| `projectId` | uuid | no | Foreign key to Project |
| `number` | int | no | The host's number of the pull request within the repository |
| `title` | text(500) | no | |
| `authorName` | text(200) | yes | The author's display name. **Sensitive property** (R8): not in events, masked in logs |
| `sourceBranch` | text(255) | no | |
| `targetBranch` | text(255) | no | |
| `headCommit` | text(64) | no | Hash of the source branch's head |
| `fromRepoKey` | text(401) | yes | `hostKey/repoKey` of the repository the source branch lives in, when the host says it (200 + 1 + 200 characters, the sizes of the two keys) |
| `isFromFork` | bool | no | True when `fromRepoKey` differs from the project's, **and true when `fromRepoKey` is null** (R5: an unknown source repository is treated as a fork) |
| `isDraft` | bool | yes | R9: true or false where the host reports drafts; **null** where it does not (an old server), never false by default |
| `state` | text | no | `open`, `merged`, `declined` or `gone` |
| `webUrl` | text(500) | yes | |
| `openedAt` | timestamp | yes | When the host says it was opened |
| `updatedAtHost` | timestamp | yes | The host's last update; the list is ordered by it (R6) |
| `closedAt` | timestamp | yes | Set when the state leaves `open` |
| `firstSeenAt` | timestamp | no | |
| `lastSeenAt` | timestamp | no | The last poll that saw it open |

Constraints: `state` in its set; `isFromFork` is true whenever `fromRepoKey` is null (R5: `fromRepoKey is not null or isFromFork`); `closedAt` is null exactly when `state` is `open`; `number` > 0. A pull request that is listed as open again (from `merged`, `declined` or `gone`) gets `state` `open` and `closedAt` null, so the constraint holds.
Indexes: unique `(tenantId, projectId, number)` (R3); `(tenantId, state, updatedAtHost)` for the list; `(tenantId, projectId, state)` for filtering by project.

## 4. What the poll writes, and how it stays safe

The poll of one project works in two phases. **First it reads the host, outside any database transaction**: the open pull requests (in pages), and, for each open row that the host did not return, the one-by-one `GetPullRequest` calls (R2). Those calls have time limits and retries and can take seconds, so no row lock is held while they run. **Then it applies everything it read in one short transaction**, so a poll that stops early (H7) or fails while reading leaves no partial state:

1. Each pull request read is an **upsert** keyed by `(projectId, number)`: insert if new, update the changed columns otherwise, set `lastSeenAt`. Two runs at once cannot create two rows (R3); the unique index decides and the loser retries as an update.
2. Rows of this project whose `state` is `open` and that the host did not return take the answer already read for them (`merged`, `declined`), or `gone` when the host could not say (R2); a row that changed in the meantime (another run) is **detected by its `version`**: the update of a row that was read in the first phase carries the `version` it was read with, and a mismatch skips that row and leaves it to the next poll, so a stale answer never overwrites a newer one.
3. Events (created, updated, closed) are written through the platform's outbox in the same transaction (the platform's rule that a change and its event are recorded together), so a consumer never hears of a change that was not saved.

A project's or a source's failure is written to its `lastPoll*` columns in a separate transaction after the attempt, so a rolled-back project does not hide its own error (R4).

## 5. Lookups and the contract

| Lookup | Served by |
|---|---|
| Get by id, get many by ids (project, pull request) | primary key |
| Search pull requests (K1, R6) | `(tenantId, state, updatedAtHost)`, `(tenantId, projectId, state)`; text over title, branch names and author with a case-insensitive `ToLower()` on both sides. **The text match is a scan, not an index lookup:** the state and project indexes narrow the rows first (open pull requests of a team number in the tens to low hundreds), then the text is compared row by row. That is acceptable at this scale; if it ever is not, a stored lower-cased search column with an index is the change, with no effect on the contract |
| Search projects | `(tenantId, sourceId, hostKey, repoKey)` and the display name |
| Resolve a project by key (K5) | with the source's name: `Source.nameKey` to `sourceId`, then the unique index `(tenantId, sourceId, hostKey, repoKey)`, which finds one row or none; without it, a search on `(tenantId, hostKey, repoKey)`: no row, one row, or the stable error `ambiguous` |
| Branch lookup (K3) | no table: the adapter asks the host at that moment |
| Clone credential (K6) | primary key of `Project`, then its `Source`; the credential is decrypted at that moment and not cached. The audit entry is written through the platform's audit before the value is returned: the project's id and the stated purpose, with the caller and the time that the platform records for every entry, never the value |

Every result carries `status` or `state`, never anything of the credential, except the answer of K6.

## 6. Notes for the implementations

- **Never deleted.** The application never physically deletes a Source, Project or PullRequest (ADR 0009: another module may hold their ids). Closed pull requests accumulate slowly (hundreds a year for a team) and are cheap; archiving can come later without a schema change.
- **PostgreSQL.** The deployment database is PostgreSQL. The module uses only the portable subset of Eolent's data layer: its indexes are plain unique and ordinary indexes (it needs no filtered or partial index), so the data contracts can run on SQL Server too.
- **Events and audit** are written through the platform's outbox; this module has no event table of its own. Poll runs are kept by the jobs module, not here.
- **Time.** All timestamps are UTC; the poll's working-day window is the job's schedule, not data.

## 7. The poll and the code host client

This section shows how the data of section 3 is filled from an old code host, and what runs where. Requirement ids refer to the [PRD](../prd/sources.md), section "Reaching the code host".

### What runs where

```mermaid
flowchart LR
    J[Poll job<br/>scheduler, every 2 min] --> P[Poll service<br/>Application layer]
    P -->|ICodeHostClient| C[BitbucketServerClient<br/>Infrastructure layer]
    C -->|HTTPS over the private network| H[(Code host)]
    P --> S[(Source, Project, PullRequest)]
    P -->|outbox, same transaction| E[events]
    C -.-> K[(Source.credentialEncrypted)]
```

- **The job** is declared in the module's manifest (R1: every two minutes, working days, 06:00–22:00 Berlin time). It runs inside the application as the `system` actor, names itself in the audit trail (`x-component`) and sets the tenant explicitly before it touches a tenant-scoped table (in the single-tenant deployment: the built-in tenant). The scheduler's claim lets one instance run it at a time; R3 makes a second run harmless anyway.
- **The poll service** (Application layer) holds the logic of section 4 and knows only the interface below, the module's stores and the outbox. It does not know HTTP.
- **The client** (Infrastructure layer) implements the interface for one product. It is registered with the platform's outside-call package, which gives it the time limits, the repeat rule for reads, the circuit and the redirect rule of H4. It is registered **with** the private-address check and the operator's list of networks for it (H8).
- **The credential** is read from `Source.credentialEncrypted` and decrypted when a call is made, put into the authorisation of that request, and not kept.

### The interface

The module's own types; no product type crosses it (H2).

| Operation | Returns | Used by |
|---|---|---|
| `TestConnection(connection)` | the host's version, or a failure name | S3, writing `serverVersion` |
| `ListRepositories(connection, hostKey?)` | repositories the host offers (key, name, default branch, addresses) | P1 (discovery) |
| `ListOpenPullRequests(connection, project, page)` | one page of open pull requests, with whether another page follows | the poll (R1) |
| `GetRepository(connection, project)` | the repository's display name and default branch | the poll (P2) |
| `GetPullRequest(connection, project, number)` | one pull request with its state | the poll, for one that vanished from the list (R2) |
| `GetBranchHead(connection, project, branch)` | the head commit of a branch, or `notFound` | K3 |

`connection` is a value made for the call and never stored: the source's base address, the authentication scheme, the user name and the credential decrypted from the source's row. A failure is one of the names of H5.

### What the Bitbucket Server client reads

The client maps the host's REST interface (version 1.0 of its API) to the types above. The oldest server is **Bitbucket Server 4.4.1** (PRD H6); the shape below is to be **verified against a real 4.4.1 server in the first build** (PRD question 2):

| Operation | The host's request (roughly) | Paging |
|---|---|---|
| connection test | the application properties | none |
| repositories | the repositories of a project, and the list of projects | `start` and `limit`; the answer says whether it is the last page and where the next starts |
| open pull requests | the pull requests of a repository, state open, newest first | the same |
| one pull request | the pull request by its number | none |
| branch head | the branches of a repository, filtered by name | the same |

Old servers differ from new ones (for example the name of the field that holds a branch's head commit changed between major versions); the client reads the variants it knows (H6) and fails with `unsupportedAnswer` when none matches. A fork is recognised from the repository the source branch lives in (R5); when the host does not say, `fromRepoKey` stays null and `isFromFork` is true.

### One poll, step by step

1. The job asks for the active sources, and for each the followed, active projects (`(tenantId, sourceId, isFollowed)`).
2. For each source: read the credential, build the connection; for each project, page through `ListOpenPullRequests` within the request limit of H7.
3. **Read first, then apply**, as in section 4: collect every page of `ListOpenPullRequests` and, for each of the project's pull requests that is `open` in the table and was not in the list, call `GetPullRequest` one by one, all **outside any transaction** (R2); then, in one short transaction, upsert by `(projectId, number)` and write the state the host reported (or `gone`).
4. Write the result: on success `lastPolledAt`, `lastPollStatus` `ok` and `consecutiveFailures` 0 on the source and the project; on a failure the stable name in `lastPollError`, `consecutiveFailures` + 1, and carry on with the next project and source (R4).

Nothing about paging or a request is stored: a poll that is cut short by H7 simply leaves its projects with an older `lastPolledAt`, and the next run starts with the projects polled least recently.

### Tests of this part

The client is tested with recorded answers (H9): a fixture folder per supported host version, one answer per operation and per failure. The poll service is tested with a fake of the interface, so it needs no HTTP.
