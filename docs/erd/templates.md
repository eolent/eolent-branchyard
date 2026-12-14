# ERD: Templates

- **Module:** `templates`, tenant-scoped (every table has a `tenantId`; in the single-tenant deployment it always holds the built-in tenant)
- **PRD:** [Templates](../prd/templates.md). Requirement ids (V3, C9 and so on) refer to it.
- **Status:** Draft
- **Date:** 2026-12-09

## 1. Diagram

```mermaid
erDiagram
    Template ||--o{ TemplateVersion : has
    Template ||--o{ HostName : "pool of"
    TemplateVersion ||--o{ Component : contains
    Component ||--o{ ComponentSetting : "settings of"
    Component ||--o{ ComponentWait : "waits for"
```

A component's `projectId` points at a project of the `sources` module. It is a plain column: no foreign key to another module (ADR 0009), and the module reads `sources` only through its Contracts.

## 2. Conventions of every table

| Column | Type | Meaning |
|---|---|---|
| `id` | uuid | Primary key, time-ordered (version 7) |
| `tenantId` | uuid | The tenant. Part of every unique index. Every query filters by it |
| `createdAt`, `updatedAt` | timestamp (UTC) | Maintained by the platform |
| `version` | text | Concurrency token (X1). On Template and TemplateVersion |

Every table has a unique key `(tenantId, id)`, and every foreign key between tables of this module includes `tenantId`; the keys below are written without it for readability. Comparison keys (`nameKey`) are computed by the application and stored.

## 3. Tables

Every table below also has the columns of section 2 (`id`, `tenantId`, `createdAt`, `updatedAt`, and `version` where section 2 says so); only the other columns are listed.

### Template

| Column | Type | Null | Notes |
|---|---|---|---|
| `name` | text(100) | no | |
| `nameKey` | text(100) | no | Comparison key of `name` |
| `description` | text(1000) | yes | |
| `status` | text | no | `active` or `deactivated` (T2) |
| `version` | text | no | Concurrency token (X1) |

Indexes: unique `(tenantId, nameKey)` (T1).

### HostName

The pool of a template. It belongs to the template, not to a version, so addresses stay stable across versions, and it **can change** after versions are published; that is why K2 leaves it out of a version's definition and K4 serves it separately. **A pool edit is guarded by the template's concurrency token (X1):** any change to a `HostName` row increments the parent `Template`'s `version` in the same transaction, the pool is saved as a whole under that token, and a stale token is refused, so two administrators cannot silently overwrite each other and "current" in K4 is something an edit can be detected against.

| Column | Type | Null | Notes |
|---|---|---|---|
| `templateId` | uuid | no | Foreign key to Template |
| `name` | text(20) | no | Lower-case letters and digits |
| `position` | int | no | Order in the pool |

Indexes: unique `(tenantId, name)` (C9: one name never belongs to two templates, and not twice to one); `(tenantId, templateId, position)` for the pool lookup of K4 (a template's pool, in order).

### TemplateVersion

| Column | Type | Null | Notes |
|---|---|---|---|
| `templateId` | uuid | no | Foreign key to Template |
| `state` | text | no | `draft`, `published` or `retired` |
| `number` | int | yes | Null while a draft; the next number of the template when published (V3) |
| `definitionText` | text (unbounded: PostgreSQL `text`, SQL Server `nvarchar(max)`) | no | The text exactly as saved (V5). **The limit of C10, 65,000 characters, is enforced by the checker, not by the column**, and counted in Unicode characters (code points), so the rule does not depend on how a database counts (UTF-16 units on SQL Server) |
| `definitionDigest` | text(64) | yes | SHA-256 of `definitionText`, set when published (V3) |
| `databaseEngine` | text | yes | `none` or `sqlserver`. Set by the checker when a draft is saved without errors; **publishing requires it** and the database requires it for published and retired versions |
| `databaseNamePattern` | text(100) | yes | Contains `{{env}}` (C8) |
| `errorCount` | int | no | Number of errors of the last check; 0 for a publishable draft |
| `publishedAt` | timestamp | yes | |
| `retiredAt` | timestamp | yes | |
| `version` | text | no | Concurrency token (X1) |

Constraints: `state` in its set; `databaseEngine` is not null when `state` is `published` or `retired`; `number`, `definitionDigest` and `publishedAt` are not null exactly when `state` is `published` or `retired`; `retiredAt` is not null exactly when `state` is `retired`; `errorCount` is 0 when `state` is not `draft`.
Indexes: unique `(tenantId, templateId, number)` where `number` is not null; unique `(tenantId, templateId)` where `state = 'draft'` (V2, one draft per template).

### Component

The parsed components of a version, kept for every version (a draft included) so they can be queried.

| Column | Type | Null | Notes |
|---|---|---|---|
| `versionId` | uuid | no | Foreign key to TemplateVersion |
| `name` | text(30) | no | C1 |
| `position` | int | no | Start order |
| `kind` | text | no | `build` or `image` |
| `projectId` | uuid | yes | The `sources` project, resolved at publish (C3). No foreign key |
| `projectKey` | text(400) | yes | `hostKey/repoKey` as written; kept so a resolved id can be shown and re-checked |
| `image` | text(300) | yes | With a tag or digest (C4). Set when `kind` is `image` |
| `dockerfile` | text(300) | yes | Path in the repository; default `Dockerfile` |
| `buildContext` | text(300) | yes | Path in the repository; default `.` |
| `command` | text(1000) | yes | |
| `port` | int | yes | Container port |
| `isExposed` | bool | no | |
| `isOneTime` | bool | no | |
| `memoryLimitMb` | int | no | C7 |
| `cpuLimit` | numeric(4,2) | no | C7, in CPUs |

Constraints: `kind` in its set; `projectKey` is not null exactly when `kind` is `build`, `image` exactly when it is `image`; `projectId` may be null only in a **draft**: it is set when the version is published (C3), which is a rule of the publish step and not a check constraint, because the version's state is in another table; `isExposed` implies `port` is not null and `isOneTime` is false (C2). **Not enforced by a database constraint:** that a build component of a **published or retired** version has a non-null `projectId`; that is a rule of the publish step (the version's state is in another table), tested by the module, and the PRD's enforcement row for V3 covers only the version's own columns.
Indexes: unique `(tenantId, versionId, name)` (C1); `(tenantId, projectId)` to find the templates that use a project.

### ComponentSetting

One environment setting of a component, with placeholders still in it.

| Column | Type | Null | Notes |
|---|---|---|---|
| `componentId` | uuid | no | Foreign key to Component |
| `name` | text(200) | no | Name of the environment variable |
| `valueTemplate` | text(2000) | no | May contain placeholders (C6) |
| `position` | int | no | The order the settings were written in (an environment is a list to the person who reads it) |

Indexes: unique `(tenantId, componentId, name)`.

### ComponentWait

The `after` relation.

| Column | Type | Null | Notes |
|---|---|---|---|
| `componentId` | uuid | no | The component that waits. Foreign key to Component |
| `waitsForId` | uuid | no | The component it waits for. Foreign key to Component; that it is in the **same version** is a rule of the checker (a foreign key cannot say it), like the absence of cycles |

Both foreign keys **cascade** (removing a component removes the waits of it and for it, which is what a discarded or replaced draft needs). SQL Server refuses two cascading paths to one table; this application's migrations are PostgreSQL only, and a SQL Server build would make `waitsForId` a plain column and delete the waits in the use case.

Indexes: unique `(tenantId, componentId, waitsForId)`. A check constraint `componentId <> waitsForId`; cycles and waiting for a component of another version are refused by the checker (C2), which a database cannot express.

## 4. What the check writes, and what it cannot

Saving a draft parses the text and, in one transaction, replaces the draft's `Component`, `ComponentSetting` and `ComponentWait` rows, sets `errorCount` and stores the text (V1). The checker (C1–C9) is domain code in this module. **The list of settings the template language knows lives in this module too** (its Contracts publish it as a description of the language), and the renderer in `environments` takes its list from there, so there is one list. **The test of C5 does not compare a list with itself**; it checks the renderer's behaviour: every setting outside the list is refused on the renderer's input path, and the renderer's output contains only keys of the allowed Compose settings, so a renderer that wrote a privileged mode or a host path would fail. The database enforces: unique names (T1, C1, C9), one draft (V2), the consistency of a published version (V3, V4), the shape of a component. It cannot enforce: cycles in `after` (C2), the reach of placeholders (C6), that a project resolves (C3, needs `sources`), limits against the installation's ceiling (C7). Those are checks of the module's domain layer, run at save and again at publish.

**Publishing** runs the full check again, resolves each repository through `sources`, writes `projectId`, takes the next number as `max(number) + 1` inside a serialisable transaction (the unique index refuses a duplicate if two publishes race), sets the digest, state and time, and publishes `templates.version.published` through the outbox.

## 5. Lookups and the contract

| Lookup | Served by |
|---|---|
| Get by id, get many by ids (template, version) | primary key |
| Search templates | `(tenantId, nameKey)` |
| Versions of a template | `(tenantId, templateId, number)` |
| Normalised definition of a published or retired version (K2) | the version row and its `Component`, `ComponentSetting` and `ComponentWait` rows by `versionId`, assembled in start order; stable because the rows of a published version never change (V3, K3). It does **not** include the host-name pool |
| Host-name pool of a template (K4) | `HostName` by `templateId`, in `position` order; current, not frozen with a version |
| Which templates use a project | `(tenantId, projectId)` on Component |

A draft is never returned by a lookup for another module (K2).

## 6. Notes for the implementations

- **Never deleted.** A published version is never physically deleted (ADR 0009: `environments` holds its id). Drafts can be discarded, which deletes the draft row and its children. Templates are deactivated.
- **Immutability** of a published version's rows is a rule of the domain layer and of the only write path (the data layer's version check), plus a test that every write operation refuses a non-draft; a database trigger is not used because it would differ between PostgreSQL and SQL Server.
- **PostgreSQL and SQL Server.** The module targets both products (its data contracts run on both); PostgreSQL is the deployment database. It uses the portable subset (filtered unique indexes exist in both products).
- **Events and audit** are written through the platform's outbox; the module has no event table.
