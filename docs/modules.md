# Branchyard modules

- **Status:** Draft, written before the application exists
- **Date:** 2026-12-09
- **Related:** [design](design.md), [build journal](building-on-eolent.md), PRDs in [docs/prd](prd/) and ERDs in [docs/erd](erd/) (added with each module)

This page says how the application is divided into modules, what each module owns, and how they may use each other. It comes first because every PRD and ERD refers to it. Branchyard follows Eolent's rules for modules (the [module author guide](https://github.com/eolent/eolent/blob/main/docs/module-author-guide.md) and [ADR 0009](https://github.com/eolent/eolent/blob/main/docs/adr/0009-cross-module-references.md)); this page only applies them.

## 1. The modules

Branchyard is an Eolent application: a modular monolith (.NET API, React web, PostgreSQL), in the single-tenant deployment mode (one team). It adds **three modules** of its own to the kernel modules that Eolent provides.

```mermaid
flowchart LR
    subgraph Branchyard
        E[environments]
        T[templates]
        S[sources]
    end
    E -->|Contracts: lookups, snapshots| T
    E -->|Contracts: lookups, snapshots| S
    subgraph Eolent kernel and platform modules
        K[identity and permissions<br/>settings, secret settings<br/>jobs, audit, events, localization]
    end
    Branchyard --> K
    S -.->|HTTPS, polling| H[(Code hosts)]
    E -.->|HTTP API| G[(Container engine)]
```

| Module | What it is for | Owns (entities) | Jobs | Depends on |
|---|---|---|---|---|
| **sources** | Knowing which code hosts, repositories and open pull requests exist | Source, Project, PullRequest | Poll the open pull requests of every active source | nothing in Branchyard |
| **templates** | Describing a system that can run as an environment: its components, how they are built and wired, which steps run once, which database it needs | Template, TemplateVersion, Component (a component may be a one-time step), ComponentSetting, ComponentWait, HostName | none | nothing in Branchyard |
| **environments** | Running copies of a template, with a chosen branch per component, and everything about their lifecycle | Environment, Slot, Deployment, DeploymentSlot, EnvironmentSecret (the limits are settings, not rows) | Sync status, expire, follow pull requests, prune, report orphans, clear old log tails | `sources` and `templates` through their Contracts only |

**Why three and not one.** The three parts change for different reasons and are used by different people: administrators connect code hosts and write templates rarely; testers create and deploy environments all day. Keeping `sources` and `templates` free of any knowledge of environments means a code host can be polled with no environment in existence, and a template can be validated and rendered in a test without a container engine. One module would also put all the jobs, the largest ERD and every permission in one place. The cost is two lookups and a few snapshots, which Eolent's rules require anyway. **Why not more:** a separate "engine" module was considered and rejected: the container engine is a dependency of how environments run (an interface with one implementation), not something with its own data, permissions or screens.

## 2. How the modules may use each other

- **No foreign keys across modules.** A reference to another module's record is an `<entity>Id` column with no database foreign key (ADR 0009).
- **Reads go through Contracts.** `environments` asks `sources` and `templates` through their Contracts projects: *get by id*, *get many by ids*, *search* and *resolve a pull request to the branch and commit it points at*. It never reads their tables.
- **Snapshots, not live links, for what a running thing depends on.** When a component slot is set, `environments` copies what it needs into the slot's own columns: the repository address, the branch, the commit, the pull request's number and title. When an environment is created, it records which template version it uses and keeps the rendered files of each deployment. Renaming a repository or deleting a branch later changes nothing about an environment that is already running (ADR 0009).
- **Referenced records are deactivated, never deleted.** A project, a pull request and a template version that another module's id may point at is deactivated (closed, retired) and the owning module publishes the event; it is never physically deleted (ADR 0009).
- **Events carry ids.** `sources.pull-request.updated` (the head commit moved) is how `environments` learns that a followed pull request moved; the event carries the ids and the new commit, not names or titles.

## 3. What Eolent already gives

None of this is written for Branchyard:

| Need | From Eolent |
|---|---|
| Users, roles, permissions, who may do what | Identity and permission services; Branchyard declares permissions per module and ships three roles (below) |
| Sign-in | The company sign-in service (OIDC): Branchyard accepts the tokens of **one configured OpenID Connect issuer** and binds each person by issuer and subject. Which provider an installation uses, and how it is set up, is a deployment decision that is not part of this repository |
| Tenancy | Single-tenant mode: every table keeps a tenant column that nobody sees, so the deployment can later become multi-tenant |
| Secrets | **One value for the whole application** (the container engine's API key): a secret setting (ADR 0020), stored encrypted, never returned by an API, never logged. **One value per record** (a code host's password per source, a generated password per environment): settings are one value per declared name, so these are **encrypted columns** (on the source's row, and on the rows of the `EnvironmentSecret` table) written with the platform's secret mechanism, write-only, as the webhooks module does for a subscription's signing secret ([ADR 0021](https://github.com/eolent/eolent/blob/main/docs/adr/0021-webhooks-in-and-out.md), the webhooks section on subscriptions) |
| Background jobs and their schedule, run history, failure events | The jobs module (ADR 0019), with the `workingDays` calendar |
| Audit trail, events and the outbox, calls to outside services, localization, generated screens, the API | The kernel and the web kit |

## 4. Roles and permissions

Each module declares its own permissions following the permission contract; the PRDs list them. The three roles are only bundles:

| Role | Who | Gets |
|---|---|---|
| **viewer** | Anyone who looks | Read access to pull requests, templates, environments and logs |
| **tester** | People who test | Viewer, plus create, deploy, extend, stop and destroy their own environments |
| **admin** | The person who runs Branchyard | Everything: code hosts and projects, templates, limits, and everyone's environments |

## 5. Outside the modules

- **Code host clients** (Bitbucket Server first, GitHub later) are an interface in `sources` with one implementation per product. A client runs **inside the application**, called by the module's poll job, over the private network; it is Eolent's usual "typed client of an outside service" (outside calls, ADR 0022; tested against recorded answers) with its password in the encrypted credential column of its source (see the Secrets row above). Nothing outside the application posts pull requests, and the supported hosts have no webhooks (see the [Sources PRD](prd/sources.md), "Reaching the code host").
- **The Compose renderer** is pure code in `environments`: template version plus slots in, one Compose file out, with an allowlist of Compose settings. It has no I/O, so it is tested with golden files.
- **The container engine adapter** (`IEnvironmentEngine`, Komodo first) is an interface in `environments` with one implementation that calls the engine's HTTP API.

## 6. Flows across modules

1. **Poll.** `sources` job → code host client → PullRequest rows; a changed head commit publishes `sources.pull-request.updated`.
2. **Create an environment.** A tester picks a template; `environments` looks the template version up through `templates`, and the template's **host-name pool** (a list owned by `templates`, an entity of the template and not of one version, returned by the template lookup and not frozen into a version); `environments` takes a free name from it, one not held by another living environment, and creates the Environment.
3. **Set a slot.** The tester picks a pull request or branch per component; `environments` resolves it through `sources` and stores the snapshot in the Slot.
4. **Deploy.** `environments` renders the Compose file, asks the engine to clone, build and start, and follows the status. Failure is recorded on the Deployment; it never changes the Slot.
5. **Follow.** On `sources.pull-request.updated`, `environments` redeploys the slots that follow that pull request.
6. **Expire.** A job stops environments past their expiry (counted in workdays), then destroys them after a grace period. An administrator can keep an environment without an expiry.

## 7. Open questions

These are open for the PRDs or for the skeleton step; they are listed here because they cut across modules. Each says where it is decided.

- **Sign-in provider.** An installation decides it (see the Sign-in row). Eolent verifies tokens of one issuer per deployment, so an installation that wants several providers puts an identity broker in front; nothing in the three modules depends on which.
- **Templates are edited as text** (decided 2026-12-09): pasted or imported, checked on save, published. A form editor is out of scope for v1.
- **Per-environment secrets** (values a template needs, such as a database password): generated by `environments` at create time and stored in the encrypted column of the rows of the `EnvironmentSecret` table, one row per secret and environment (see section 3); the [environments PRD](prd/environments.md) states how.

## 8. Order of work

1. This page.
2. For each module, a PRD and an ERD in one pull request: `sources`, then `templates`, then `environments`. Each pair is reviewed before anything is generated.
3. The application skeleton: generated with the Eolent tools from the three ERDs (entities, first migration, screens), with every requirement still without a test.
4. Slices, one topic each, each ending with tests that name their requirement.
