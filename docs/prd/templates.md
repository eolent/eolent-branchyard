# PRD: Templates

- **Module:** `templates`
- **Status:** Draft
- **ERD:** [Templates](../erd/templates.md)
- **Date:** 2026-12-09
- **Depends on:** `sources` through its Contracts only, to resolve the repositories a template names (see [the module map](../modules.md))
- **Used by:** `environments`, which creates environments from a published template version and renders them.

## 1. Purpose

A system that Branchyard can run is described once, in a **template**: which components it has (built from repositories, or started from images), how they are wired together, which steps run once (a database migration, a seed), which database it needs, and which host names its environments may take. A person who tests should never write this; an administrator writes it once and checks it. `templates` keeps the descriptions, checks them when they are saved, and freezes each published version so that an environment always knows exactly what it was started from.

## 2. Users

| Who | What they do |
|---|---|
| Administrator | Writes templates (as text), saves drafts, fixes the errors the checks report, publishes and retires versions |
| Tester, developer, viewer | Read templates, to see what an environment of that kind contains |
| `environments` | Looks published versions up through the module's Contracts |

## 3. Concepts

- **Template.** A named system, for example "web shop". It has versions and a pool of host names.
- **Version.** One text description of the template (YAML), checked on save. A version is a **draft** while it is edited, **published** when it is frozen and numbered, and **retired** when no new environment may start from it.
- **Component.** One part of the system, started as a container. It is **built** from a repository (a Dockerfile in a project that `sources` knows) or **started from an image**. A component can be **exposed** (reachable by a browser at its own address) and can be a **one-time step** (it runs to completion, such as a migration, and is not kept running).
- **Placeholder.** A value filled in per environment when it is rendered: the environment's name, the connection string of its database, another component's address, a generated secret.
- **Host-name pool.** The fixed list of names an environment of this template may take. A name decides the addresses of the environment's exposed components.

### What a template looks like

An example for a three-part system (a one-time database migration, an API, a web front end):

```yaml
name: web-shop
database: { engine: sqlserver, name: "shop_{{env}}" }
hostNames: [shopa, shopb, shopc]
components:
  migrator: { once: true, project: acme/shop-migrator,
              env: { ConnectionStrings__Main: "{{database.connectionString}}" } }
  api:      { after: migrator, project: acme/shop-api, port: 8080, expose: true,
              memory: 1g,
              env: { ConnectionStrings__Main: "{{database.connectionString}}" } }
  web:      { after: api, project: acme/shop-web, port: 8080, expose: true,
              env: { API_URL: "{{api.url}}" } }
```

## 4. Requirements

### Templates

- **T1.** An administrator can create a template with a name and a description. The name is unique regardless of case, and so is every host name of the pool within one template.
- **T2.** A template can be deactivated and reactivated. A deactivated template accepts no new version and offers none to new environments; its versions stay readable.

### Versions

- **V1.** A version is created and edited as text. Saving checks it and returns **every** error at once, each with the path of the setting it concerns (for example `components.api.after`); nothing is silently ignored, and a **draft with errors can be saved** so work is not lost, but it cannot be published.
- **V2.** A template has at most one draft at a time. Editing replaces the draft's text.
- **V3.** Publishing a draft that has no errors freezes it: it gets the next version number of the template, a digest of its exact text and the time, and it can never change again. The digest is the same whenever the text is the same.
- **V4.** A published version can be retired. A retired version cannot be chosen for a new environment and is never deleted.
- **V5.** The exact text of any version can be read back as it was saved, and a version can be copied into a new draft of the same template. **If the template already has a draft, the copy is refused** with a clear message (`DraftExists`); the person discards or publishes the draft first (V2), so a copy never overwrites someone's work.

### What the checks refuse

- **C1.** Component names are lower-case letters and digits with single hyphens inside, at most 30 characters, and unique in the version. Host names are lower-case letters and digits only, at most 20 characters.
- **C2.** `after` names components of the same version and the order has no cycle. `after` a one-time step means "it finished successfully", `after` a running component means "it is healthy". A one-time step is never exposed.
- **C3.** A built component names its repository as `<host key>/<repository key>`. Publishing resolves each one through `sources` to a project that exists and is active; a repository that does not resolve, or resolves to more than one, is an error. The version keeps the project's id and its key.
- **C4.** An image component names an image with an explicit tag or digest; `latest` alone and no tag are refused.
- **C5.** **The text can only say what the renderer knows how to write.** Settings the template language does not define (for example privileged mode, host paths, host networking, extra capabilities, published host ports, the container engine's socket) are refused as unknown settings, never ignored and never passed on. The list of settings is the language, and a new one is a change of the product, not of a template.
- **C6.** Placeholders are only those the module defines: `{{env}}`, `{{database.connectionString}}`, `{{<component>.url}}` (only for an exposed component of the same version) and `{{secret.<name>}}` for a secret generated per environment. An unknown placeholder, a reference to a component that does not exist or is not exposed, or a reference cycle, is an error.
- **C7.** Every component has a memory limit and a CPU limit; the template may state them, otherwise defaults apply. A limit above the installation's ceiling is an error.
- **C8.** The database is `none` or one of the engines the product supports (`sqlserver` first). A database name must contain `{{env}}`, so two environments never share one.
- **C9.** The host-name pool is required when a component is exposed, and every name must be free of every other template's pool, so one name never belongs to two templates.

- **C10.** The text is read as **restricted YAML**: only maps, lists and text; no anchors or aliases, no custom tags, no merge keys, no repeated keys, no document longer than **65,000 characters** (Unicode characters, not bytes; counted by the checker, not by the column) or nested deeper than a fixed depth. **Every plain value is read as text** (`on`, `1.0`, `no` and `0123` are the text they are, never a boolean or a number); a setting that needs a number or a size says so in the language (`port`, `memory`) and is read by the checker. A text that breaks these rules is an error with its path, like any other (V1).

- **V6.** *(The operations, decided 2026-12-14.)* A draft is started with `POST /templates/{id}/versions` from a text or from a copy of another version (V5), saved again with `PUT /template-versions/{id}` under the draft's version (X1) and discarded with `DELETE`; a deactivated template refuses a new draft (T2, `Templates.Template.Deactivated`); a second draft is `Templates.Version.DraftExists` (409); changing or discarding a published or retired version is `Templates.Version.NotDraft` (409). Reading a draft checks it again against the template's current pool, so the errors shown are the ones it has now. A text longer than 200,000 characters is refused at once (the checker's own limit of 65,000 is an error of the draft, which can still be saved).
- **V7.** *(Publish and retire, decided 2026-12-14.)* `POST /template-versions/{id}/publish` and `/retire` take the version token (X1) and the permissions `Templates.Versions.Publish` and `Retire`. Publishing checks the text again against the template's current pool and resolves every build component's repository through `sources` (C3); each error is refused as a validation error (HTTP 400) with its path, and nothing changes. A repository that is not found, is ambiguous or is deactivated is `Templates.Publish.ProjectNotFound`, `ProjectAmbiguous` or `ProjectDeactivated` at `/components/<name>/project`. A deactivated template publishes nothing (T2). The number is the highest number of the template plus one: a template has one draft at a time, so two publishes cannot race, and the unique index of the number is the backstop. The digest is the lower-case hexadecimal SHA-256 of the text's UTF-8 bytes. The events `templates.version.published` and `.retired` carry the template id, the version id and the number. Retiring a version that is not published is `Templates.Version.NotPublished` (409); retiring keeps the version and its components.

- **C11.** *(Decisions of the first build, 2026-12-14.)* The text's `name` and `hostNames` are checked but not kept: the template owns its name and its pool (K4). `database` is required, as `none` or an engine with a name. Unless an installation says otherwise, a component with no stated limits gets 512 MB and 0.5 CPU, and the ceilings are 4096 MB and 2 CPUs (C7, open question 3). `after: x` means `after: [x]`. `dockerfile` and `context` stay inside the repository. A database name has letters, digits and `_` only around `{{env}}`, so the renderer never receives an identifier that needs quoting. C9's pool requirement is checked against the size of the template's current pool.

### Contract offered to other modules

- **K1.** The Contracts offer, for templates and for versions: **get by id**, **get many by ids** and **search**. Every result carries the state.
- **K2.** A version lookup of a **published or retired** version returns its **normalised definition** as a structured value: the components in start order with their kind, repository (project id and key) or image, ports, exposure, one-time flag, limits, environment settings and `after`; the database and the digest. A draft is never offered to another module. The **host-name pool is not part of a version**: it belongs to the template and can change, so it is offered by K4.
- **K3.** A published version's lookup answers the same value for as long as the version exists; it never changes (V3).
- **K4.** A template lookup returns the template's **current** host-name pool, in order. It is current, not frozen: `environments` reads it when it creates an environment and keeps the name it chose.

### Concurrency and repeats

- **X1.** A change to a template or a draft needs the record's version (an `If-Match` precondition), and a stale version is refused. Creating a template can be repeated safely with the same idempotency key. Two people editing the same draft: the second save is refused, not merged.

## 5. Lifecycles

| Entity | States | Transitions |
|---|---|---|
| Template | active, deactivated | active ⇄ deactivated |
| Version | draft, published, retired | draft → published (V3); published → retired (V4); a draft may be replaced or discarded; nothing leaves `retired` |

## 6. Permissions

| Permission | Allows |
|---|---|
| `Templates.Templates.Read` | read templates, versions and their text |
| `Templates.Templates.Create` / `Update` / `Deactivate` | templates and their host-name pool |
| `Templates.Versions.Edit` | start, save and discard a draft (V1, V2, V5) |
| `Templates.Versions.Publish` / `Retire` | V3, V4 |

The viewer and tester roles get `Read`; the administrator gets everything.

## 7. Events

`templates.template.created`, `.updated`, `.deactivated`, `.reactivated`; `templates.version.published`, `.retired`. An event carries the ids and the version number, never the text of a definition.

## 8. Out of scope for v1

- A visual editor with a live preview; v1 is text with checks. A preview of the rendered Compose file is part of `environments`.
- A template stored in the repository it describes (so a pull request can change its own template); later, if asked.
- Including or inheriting another template.
- Database engines other than `sqlserver` and `none`; volumes shared between environments; ports published on the host.
- Importing a Docker Compose file.

## 9. Open questions

1. **Shape of the text: decided 2026-12-09, YAML.** The stored form is the text plus its normalised structure. To keep YAML's quirks out (implicit typing, anchors), C10 says how it is read.
2. **Repository that later disappears.** Existing published versions keep the project's id and key. Whether `environments` may still create an environment from such a version is decided in its PRD.
3. **Ceilings for limits (C7)** are installation settings; their defaults are decided in the first build.

## 10. Enforced by

| Requirement | Check |
|---|---|
| T1 (names), C9 | Unique indexes (see the [ERD](../erd/templates.md)) and a contract test where two writers race |
| V2 | A unique index: one draft per template |
| V3, K3 | A check constraint that a published version has a number, a digest and a time (the `projectId` of its build components is set and checked by the publish step, tested by the module, not by a constraint), a test that saving a published version is refused, and a test that the digest is stable |
| K4 | A test that the host-name pool is read from the template (so an edit of the pool is seen at once) and is not part of any version's definition |
| C1–C8, C10 | A table-driven test of the checker with one case per rule (C10 included: an anchor, a tag, a merge key, a repeated key, `no` and `0123` as text) and a fixture of valid templates; a test that every setting the language defines is covered by a renderer golden file |
| C5 | A test that each setting on the list of refused ones is refused, and a test of the **renderer's behaviour**: for every setting outside the language's list, the renderer refuses the input, and for every listed setting its output contains only keys of the allowed Compose settings, so a renderer that wrote privileged mode or a host path would fail it |
| T2, V1, V4, V5 | Domain and acceptance tests of the module |
| K1, K2 | The module's Contracts tests |
| X1 | The black-box conformance suite for concurrency and idempotency |
| Permissions, events | The module manifest, validated by the manifest checks |
