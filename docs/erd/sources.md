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

Nothing in this module has a foreign key to another module, and no other module has one to this module (ADR 0009). The credential of a source is not in any table: it is a secret setting, and the `Source` row only names it.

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
| `baseUrl` | text(500) | no | Absolute address of the host, without a trailing slash |
| `baseUrlKey` | text(500) | no | Comparison key of `baseUrl` |
| `credentialSetting` | text(200) | no | The **name** of the secret setting that holds the credential (S1). Never the value. **Provisional:** it follows the fallback of the PRD's question 1 (one secret setting per source, named `sources.credential.<sourceId>`); if Eolent's settings module offers a secret per record, this column goes away |
| `status` | text | no | `active` or `deactivated` |
| `lastPolledAt` | timestamp | yes | Start of the last poll of this source |
| `lastPollStatus` | text | no | `never`, `ok` or `failed` |
| `lastPollError` | text(500) | yes | Short summary of the last failure, without the credential (S5) |
| `consecutiveFailures` | int | no | Polls failed in a row; 0 after a success |

Constraints: `kind`, `status` and `lastPollStatus` in their sets; `consecutiveFailures` >= 0; `lastPollError` is null unless `lastPollStatus` is `failed`.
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
| `state` | text | no | `open`, `merged`, `declined` or `gone` |
| `webUrl` | text(500) | yes | |
| `openedAt` | timestamp | yes | When the host says it was opened |
| `updatedAtHost` | timestamp | yes | The host's last update; the list is ordered by it (R6) |
| `closedAt` | timestamp | yes | Set when the state leaves `open` |
| `firstSeenAt` | timestamp | no | |
| `lastSeenAt` | timestamp | no | The last poll that saw it open |

Constraints: `state` in its set; `closedAt` is null exactly when `state` is `open`; `number` > 0. A pull request that is listed as open again (from `merged`, `declined` or `gone`) gets `state` `open` and `closedAt` null, so the constraint holds.
Indexes: unique `(tenantId, projectId, number)` (R3); `(tenantId, state, updatedAtHost)` for the list; `(tenantId, projectId, state)` for filtering by project.

## 4. What the poll writes, and how it stays safe

The poll of one project reads the host's open pull requests and applies them in one transaction:

1. Each one is an **upsert** keyed by `(projectId, number)`: insert if new, update the changed columns otherwise, set `lastSeenAt`. Two runs at once cannot create two rows (R3); the unique index decides and the loser retries as an update.
2. Rows of this project whose `state` is `open` and that the host did not return are looked up one by one at the host, and take its answer (`merged`, `declined`), or `gone` when the host cannot say (R2).
3. Events (created, updated, closed) are written through the platform's outbox in the same transaction (X1 of the platform), so a consumer never hears of a change that was not saved.

A project's or a source's failure is written to its `lastPoll*` columns in a separate transaction after the attempt, so a rolled-back project does not hide its own error (R4).

## 5. Lookups and the contract

| Lookup | Served by |
|---|---|
| Get by id, get many by ids (project, pull request) | primary key |
| Search pull requests (K1, R6) | `(tenantId, state, updatedAtHost)`, `(tenantId, projectId, state)`; text over title, branch names and author with a case-insensitive `ToLower()` on both sides. **The text match is a scan, not an index lookup:** the state and project indexes narrow the rows first (open pull requests of a team number in the tens to low hundreds), then the text is compared row by row. That is acceptable at this scale; if it ever is not, a stored lower-cased search column with an index is the change, with no effect on the contract |
| Search projects | `(tenantId, sourceId, hostKey, repoKey)` and the display name |
| Resolve a project by key (K5) | with the source's name: `Source.nameKey` to `sourceId`, then the unique index `(tenantId, sourceId, hostKey, repoKey)`, which finds one row or none; without it, a search on `(tenantId, hostKey, repoKey)`: no row, one row, or the stable error `ambiguous` |
| Branch lookup (K3) | no table: the adapter asks the host at that moment |

Every result carries `status` or `state`, never the credential setting's name.

## 6. Notes for the implementations

- **Never deleted.** The application never physically deletes a Source, Project or PullRequest (ADR 0009: another module may hold their ids). Closed pull requests accumulate slowly (hundreds a year for a team) and are cheap; archiving can come later without a schema change.
- **PostgreSQL.** The deployment database is PostgreSQL. The module uses only the portable subset of Eolent's data layer (filtered unique indexes work on both products), so the data contracts can run on SQL Server too.
- **Events and audit** are written through the platform's outbox; this module has no event table of its own. Poll runs are kept by the jobs module, not here.
- **Time.** All timestamps are UTC; the poll's working-day window is the job's schedule, not data.
