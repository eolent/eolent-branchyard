# PRD: Environments

- **Module:** `environments`
- **Status:** Draft
- **ERD:** [Environments](../erd/environments.md)
- **Date:** 2026-12-09
- **Depends on:** `templates` and `sources`, through their Contracts only (see [the module map](../modules.md))
- **Used by:** nothing in Branchyard; the web shows its answers next to pull requests (see K1).

## 1. Purpose

An **environment** is a named, isolated running copy of a template in which each component runs a chosen branch or pull request. It is the thing a tester asks for, opens in a browser, changes one part of, extends, stops and finally destroys. `environments` holds everything about that life: who owns it, which version of which template it came from, what runs in each slot, every attempt to bring it to its wanted state, how long it may live, and how many may exist and run. It renders the files the container engine runs, drives the engine, and keeps the engine's view and its own record honest with each other.

## 2. Users

| Who | What they do |
|---|---|
| Tester | Creates an environment from a template, picks a branch or pull request per component, opens the links, changes a slot, extends, stops and destroys their own |
| Developer | The same, to look at their own pull request together with others |
| Administrator | The same for anyone's environment; sets the limits; sees what the engine runs that Branchyard does not know |
| Viewer | Looks at environments, their status and logs |
| The jobs | Keep the record and the engine in step, expire, follow pull requests, report orphans; act as the system |

## 3. Concepts

- **Environment.** A running copy of one version of one template. It has a **name** a person chooses, a **host name** from the template's pool (which decides its addresses), an **owner**, an **expiry**, a **wanted state** (`running`, `stopped`, `destroyed`) and an **observed state** that Branchyard last saw at the engine.
- **Slot.** One per **built** component of the template version: which ref that component runs. A ref is the repository's default branch, a named branch, or a pull request, which can **follow** its head (redeploys when it moves) or be **pinned** to one commit. What the slot resolved to (the repository address, branch, commit, pull request number and title) is a **snapshot** in the slot, so changes at the code host do not alter a running environment.
- **Deployment.** One attempt to bring the environment to its wanted state. It records the reason, the commits it used, the rendered files (secrets hidden), the outcome and the tail of the log.
- **Limits.** Installation settings: how many environments may run, how many deployments may build at once, the default and maximum expiry, the grace before destroying.
- **Workday.** Monday to Friday, the days the server runs. Expiry and grace are counted in workdays.

## 4. Requirements

### Environments

- **E1.** A person with the right can create an environment from a **published, not retired** version of an **active** template. They give a name, may ask for a host name from the pool, and set an expiry (default 3 workdays, at most 10). The owner is the person who created it. A repository of the template that is no longer active at `sources` makes creating refused, naming the repository.
- **E2.** The name is unique among environments that are not destroyed, regardless of case. The host name comes from the template's pool: the one requested if it is free, else the first free one in pool order; when none is free the request is refused and says which environments hold the names, so someone can destroy one. A host name is held from creation until the environment is destroyed, whether it runs or is stopped.
- **E3.** An owner can change, deploy, extend, stop, start and destroy their own environments. A person with the "any" right can do so to anyone's. A viewer can only look.
- **E4.** The **wanted state** is the record's, the engine's state is only observed. A job compares them every minute, shows a difference, and acts on one case only: something Branchyard wants stopped or destroyed that the engine runs is stopped or destroyed again (for example after the server restarts).
- **E5.** **Expiry** is a date and time the owner always sees, with the workdays left. An environment past its expiry is stopped by a job within ten minutes. A stopped environment is destroyed when it has been stopped for the grace period (3 workdays), counted from its **last stop**: starting it clears the countdown and the next stop begins a new one (the ERD's `destroyAt` is computed from the last `stoppedAt`). Extending adds workdays to the expiry (to now, when it has passed), and the total from now is never more than 10 workdays.
  *Decisions (2026-12-14, the first build of expiry).* A workday is Monday to Friday in UTC, with no calendar of holidays; `n` workdays from a moment end `n` workday boundaries later at the same time of day (Friday evening plus one is Monday evening), and the workdays left are the whole ones until then. A create takes `expiryWorkdays` (1 to the longest life, default 3); a longer one is refused (`ExpiryTooFar`). **Extend** (`POST .../extend` with `workdays`, `If-Match`) adds workdays to the expiry (to now, when it has passed and the worker has not yet stopped it) and is refused when the total from now would be over the longest life; only a running environment can be extended. **Start** gives an environment whose expiry has passed the default life from now, since it would be stopped again at once otherwise. The worker (every minute, which meets "within ten minutes") stops an expired running environment with the stop of E6 and destroys a stopped one when the grace has passed from its last stop; `destroyAt` is computed, not stored, so changing the grace setting moves the destroy time of environments that are already stopped. Settings: `Environments.DefaultExpiryWorkdays` (3), `MaxExpiryWorkdays` (10), `DestroyGraceWorkdays` (3). Events (`expiring`, `extended`) are not built yet.
- **E6.** **Stop** keeps the environment's data and frees its processor and memory; **start** brings it back and waits until its components are healthy; **destroy** removes everything of it, including its database and login and its clones, and frees its host name **only when that removal has finished**: the name and the database name stay taken while the environment is being destroyed, so a new environment never meets the old one's containers or database. Destroy cannot be undone, and the destroyed environment's record stays for history.
  *Decisions (2026-12-14, the first build of stop and start).* Stop and start are operations of an environment (`POST .../stop`, `POST .../start`, each with `If-Match`, permission `ChangeOwn` or `ChangeAny`). A stop is wanted at once, cancels a waiting deployment and leaves the stopping to the worker, which stops the containers (the engine's stop keeps volumes and data) and confirms it (`observedState` `stopped`); the database, its login, the secrets, the clones and the host name stay. A start needs a **place** of the running limit (the setting `Environments.MaxRunning`, 1; `Environments.MaxEnvironments`, 10, is the most environments that exist, stopped ones included) by the ERD's one definition, and **waits for one in the queue of D7**. A start deploys again with the refs of the last deployment resolved anew, or with the refs the request names (so a slot of a stopped environment is changed by its start, L5). A redeploy of a stopped environment is refused. Every worker run reads a stopped environment's state and stops containers that run again (E4).
- **E7.** An environment reports its **links**: the address of each exposed component, built from the component name and the host name.

- **E8.** An administrator can **move an environment to a newer published version of its template**. The environment keeps its name, host name, database, owner and expiry. Slots are matched to components **by name**: a component present in both keeps its slot, one added by the newer version gets a slot on the default branch, one removed loses its slot. The newer version must be published (not retired), have a higher number, and use the same database engine and database name pattern, otherwise the move is refused with the reason. The move is a deployment (reason `upgrade`); the one-time steps of the newer version run again, so a migration reaches the existing database. The environment's record shows which version it came from and which it runs now.

### Slots

- **L1.** Every built component of the version has a slot, set when the environment is created (default: the repository's default branch). A component started from an image has none.
- **L2.** A slot is set to the default branch, to a branch by name, or to a pull request. A branch or default branch is resolved through `sources` to its head commit at that moment; a pull request is resolved through `sources`. The result is stored in the slot.
- **L3.** A pull request **from a fork** is refused for a slot, with the reason. So is a pull request that is not open.
- **L4.** A slot set to a pull request can **follow** its head or be **pinned** to the commit it had. A following slot is redeployed when `sources` reports a new head commit of that pull request. When the pull request is merged, declined or gone, the slot stops following and the environment shows a notice; nothing is undeployed.
- **L5.** Changing a slot of a **running** environment deploys that component only; the others are not rebuilt or restarted. Changing a slot of a **stopped** environment (or a followed pull request moving while it is stopped) only **records** the new wish: nothing is built or started and no place is needed; the next start builds with the slots as they are then.
  *Decisions (2026-12-15, the first build of follow).* The check runs every worker run for each running environment with in-process lookups of `sources` (no call to the code host), so its cost is a read per followed slot per minute. A pull request slot **follows by default** and is **pinned** when the choice says `pinned: true` (a slot that has no such flag, from before, follows). Each worker run, for every running environment that has no deployment queued or building, a followed slot whose pull request is open and whose head commit differs from the slot's gets a new deployment (reason `follow`, requested by the system, so no person; it never waits for capacity because the environment holds its place), built in the same run. A deployment that failed is not repeated for the same head: the next one comes when the head moves again. A followed pull request that is merged, declined or gone is not followed any more: the environment keeps its last commit, nothing is undeployed, and `followNotice` (`component: state`) says so while the pull request is not open (it is read again each run while the environment runs, so a pull request that is open again is followed again; no marker is stored; a stopped environment keeps the notice it had when it stopped, and the text is cut at 200 characters). A start or a redeploy that does not name the component keeps such a slot as it was (and a pinned one on its commit), and does not fail on it; only a pull request chosen now must be open. An environment that is stopped, or whose request waits (for capacity or behind a build), is left alone; a start resolves the heads anew. The deployment rebuilds the stack and the engine skips what did not change, so a changed component is the one that is rebuilt (the compose of unchanged components is the same). Unlike a start or a redeploy, a follow does not resolve branch heads anew: only the moved pull request changes.

### Deployments

- **D1.** Creating an environment, changing a slot, starting it and a followed pull request moving each request a deployment. An environment has **at most one deployment running and one waiting**; a new request while one waits replaces the waiting one (the latest wish wins), and a request while one runs waits behind it. **The exception: a request that waits for capacity (a create or a start, D7) is never replaced.** A slot change or a follow that arrives meanwhile only records the new wish in the slot (L5), and the waiting deployment uses the slots as they are when it finally runs; so the start is never lost and no place is counted that was never granted. (To replace the waiting one, the old request is marked `superseded` first and the new one is stored second, in one transaction, because the database allows only one waiting request.) These waiting requests, and the waits of D7 and D8, are all waiting **deployments**: there is one queue.
- **D2.** A deployment records its reason, who or what requested it, the time it was requested, started and finished, the commit of each slot it used, the outcome (`succeeded`, `failed`, `cancelled`, `superseded`), a short failure code and summary, the identifier of the engine's own record, and the **tail of the log**, which is kept **7 days after the deployment finished** (decided 2026-12-09; the setting `logRetentionDays`), also after the environment is destroyed, and then cleared; the rest of the deployment's record stays.
- **D3.** A failed deployment does not change any slot. **When the first deployment of a new environment fails, the system stops the environment**, so its place is released once the engine confirms and one failed create cannot block the limit for everyone; the environment stays for diagnosis (its log tail and failure summary) and can be started again, which queues for capacity like any start. The environment shows the last deployment that succeeded and the failed one next to it. *First build:* the failed first deployment (a `create`) sets the environment wanted `stopped` and the worker stops it; the failure stays on the deployment.
- **D4.** The files the engine runs are **rendered from the template version and the slots** by one function with no side effects. It writes only settings its list allows. A rendering that would need a setting outside the list is refused, and the deployment fails before anything reaches the engine.
- **D5.** **Secrets** an environment needs (generated passwords, among them the password of its database login) are created per environment, stored **encrypted, one value per secret and environment** (Eolent's secret settings are one value per declared name, so these are encrypted columns written with the platform's secret mechanism), and handed to the engine only inside the files it runs. The rendering kept in the deployment shows them as placeholders, and no API, log or event returns their value. The **name** of the database login is an identifier, not a secret, and is shown with the environment. What is stored from the engine's output (the log tail, the failure summary and the observation note), and every live log that is returned, has the values of the environment's secrets replaced by their names **before** it is stored or returned, **in every form they can take in that output** (as they are, percent-encoded, base64 or hex, escaped for JSON or a shell; the ERD says how, and generated secrets are letters and digits only so most forms coincide).
- **D6.** Before the first deployment of an environment with a database, its database and login are created; when the environment is destroyed they are dropped. A failure to create them fails the deployment.
  *Decisions (2026-12-14).* A template says `database: sqlserver` and a name pattern with `{{env}}` (the host name); with `database: none` nothing changes (such a template may run its own database as a component). Branchyard keeps **one** administrator connection in settings (`Environments.Database.*`: the server address and administrator login for Branchyard itself, the secret administrator password, the server name and network the environment's containers use, and an optional collation); without them a deployment of a database template fails with `Environments.Database.NotConfigured`. The login is `by_<host name>`; its password is the reserved secret `database.password`, generated with the others (D5). The template reaches them as `{{database.connectionString}}` (an ADO.NET string); only a component that uses it joins the external network `database`. Creating is repeatable (a second run sets the password again and keeps the data), dropping closes open connections first, repeats safely, and runs after the engine has removed the stack; a failed drop leaves the environment as it is and the next run of the job tries again. **The database settings must stay set while any environment has a database:** without them a destroy cannot finish, and the environment says so in its observation note until they are restored. The stored secret is the authority for the login's password, set again on every deployment, so a password changed at the server by hand is overwritten. The names reaching T-SQL are plain identifiers checked before they are sent, and quoted by the server.
- **D7.** **Capacity.** At most the configured number of environments are **running** at once (it starts at 1). A request to create or start one beyond that waits in a queue, ordered by the time of the request, with the message "waiting for capacity" and its position. When a running environment stops or is destroyed, the first in the queue proceeds. **Only a create or a start waits for capacity**: a slot change, a follow or an upgrade of an environment that already holds a place never waits for capacity and never gives its place up, and of a stopped environment records the wish only (L5). **What counts as holding a place is defined once, in the ERD, section 5, and nothing else counts.** In words: a place is taken when the queue grants it (not when a create or a start is requested), and it is released only when the engine has confirmed the containers are stopped or removed (not when the stop is requested), so the running containers never exceed the limit even when the engine is slow.
  *Decisions (2026-12-14, the first build of the queue).* A create or a start never takes a place itself: it stores a deployment with `waitingFor` `capacity` and returns. **Only the worker grants places**, in each run after the stops of that run have been confirmed: the queue is the queued deployments that wait for capacity, oldest request first, and as many are let through (`waitingFor` becomes empty, so the same run builds them) as there are free places, counted by the ERD's one definition without the environments that wait. The job runs one at a time, so two requests cannot both take the last place (X2) by construction, with no lock; a database that is shared by two jobs would need one. A request of an environment that is no longer wanted running is cancelled; a stop, a destroy and an expiry cancel the request. The environment shows `waitingFor` on its last deployment and its `queuePosition` (1 is next). A stop that is requested and taken back by a start before the worker ran leaves the containers running: that environment keeps its place (its observed state is still running), its own request is let through without taking another, and a place is released only when the engine confirms the stop, as the ERD defines it. A request that waits is never replaced (D1): a redeploy behind it is refused. The wait for a build slot (D8, `waitingFor` `build`) is not a separate state yet: the worker builds one deployment at a time.
- **D8.** At most the configured number of deployments **build** at once (it starts at 1); the rest wait in the same queue, in order.
- **D9.** A person can ask for a **preview** of the rendering of an environment as it would be deployed now, with secrets as placeholders. A preview changes nothing.

### Reports and the contract

- **K1.** The Contracts offer: which environments (not destroyed) have a slot on each of a set of pull request ids, with each environment's name, state and links. The web uses it for the "runs in" column of the pull request list.
- **M1.** Every workday morning a job lists what the engine has under Branchyard's naming that Branchyard has no record of, and what Branchyard records that the engine lacks. It **reports**, it never deletes. An administrator can read the last report.
- **M2.** Every workday morning a job asks the engine to remove unused images and build cache; a warning is raised when the server's data disk is over 80 % full.
- **M3.** Every workday morning a job clears the log tail of every deployment that finished more than `logRetentionDays` (7) days ago (D2). It changes nothing else of the deployment.

### Concurrency and repeats

- **X1.** A change to an environment needs the record's version (an `If-Match` precondition), and a stale version is refused. Creating an environment and requesting a deployment can be repeated safely with the same idempotency key, and the repeat returns the first result.
- **X2.** Two requests that would both take the last free host name, or both fill the last place of the running limit, cannot both succeed: one is refused or queued.

## 5. Lifecycles

| Entity | States | Transitions |
|---|---|---|
| Environment (wanted) | running, stopped, destroyed | running ⇄ stopped; either → destroyed (final); a new environment is wanted running |
| Environment (observed) | unknown, creating, running, degraded, stopped, failed, destroyed | set from the engine's answers, never by a person; a one-time step that has run to completion does not make it degraded, one that exited with an error does; when the engine cannot be read, the last state stays and the environment gets a note |
| Deployment | queued, building, starting, succeeded, failed, cancelled, superseded | queued → building → starting → succeeded; building or starting → failed (the build or the start failed); queued → cancelled or superseded; nothing leaves a final state |

## 6. Permissions

| Permission | Allows |
|---|---|
| `Environments.Environments.Read` | list and read environments, slots, deployments and logs, links (K1) |
| `Environments.Environments.Create` | E1 |
| `Environments.Environments.ChangeOwn` | deploy, change slots, extend, stop, start and destroy one's own (E3) |
| `Environments.Environments.ChangeAny` | the same for anyone's |
| `Environments.Preview.Read` | D9 |
| `Environments.Environments.Upgrade` | E8 (the administrator only) |
| `Environments.Settings.Manage` | the limits |
| `Environments.Reports.Read` | the report of M1 |

The viewer role gets `Read`; the tester role gets `Read`, `Create`, `ChangeOwn` and `Preview.Read`; the administrator gets all.

## 7. Events

`environments.environment.created`, `.ready` (all components healthy), `.failed`, `.stopped`, `.started`, `.expiring` (one workday before it stops), `.extended`, `.upgraded`, `.destroyed`; `environments.deployment.started`, `.succeeded`, `.failed`. An event carries the ids, the state and the host name; it never carries a name of a person or a secret.

*Decisions (2026-12-14, the first build of the events).* Every event is created through the outbox in the same transaction as the change, so it is published once and only if the change is saved. `created` and `started` are published when asked (the use case); `stopped` when the engine has confirmed the stop (not when it was asked), once, whoever asked (the owner, the expiry or a failed first deployment); `ready` and `deployment.succeeded` when a deployment succeeds, `failed` and `deployment.failed` when one fails, `deployment.started` when the build begins; `extended` with an extension; `destroyed` when the removal has finished. `expiring` is published by the worker once per expiry, the first run in which the expiry is within one workday (a stored `ExpiringNoticeFor` remembers the expiry it was published for, so an extension allows the next notice); an environment that is created with less than a workday of life gets its notice at once. `upgraded` is published when the upgrade (E8) is built.

## 8. Out of scope for v1

- Copies of data between environments, snapshots, and production data of any kind: every environment starts from the template's own seed.
- More than one server; moving an environment between servers.
- Writing back to the code host (a comment or a status with the environment's link); planned as an option after the first release.
- Changing the rendered files by hand, per environment.
- Starting environments on a timetable, and cost reports.
- A transfer of ownership to another person, and what happens to a deactivated user's environments (they stay until they expire; an administrator can destroy them).

## 9. Open questions

1. **Resume after the server restarts.** After a server start, Branchyard (not the engine's own restart policy) decides what runs. Whether the start order of several environments needs a rule beyond the queue is left to the first build, which sets the limit at 1.
2. **Logs: decided 2026-12-09, 7 days.** The tail of each deployment's log is kept for 7 days after the deployment finished (D2, M3); the running containers' logs are read live from the engine and pass through **the same replacement as the stored tail** (D5): every value of the environment's secrets is replaced by its name before a log is returned, so a live read shows no secret value either. A longer tail or longer retention is a setting, not a change of requirements.
3. **A template version retired while environments use it: decided 2026-12-09.** They keep running. Their **rendering inputs** (the components, their build and wiring, as the version defines them) are copied into the environment when it is created or moved, so a slot change, a restart or a preview still renders without the retired version. An administrator may move them to a newer published version (E8).

## 10. Enforced by

| Requirement | Check |
|---|---|
| E2, X2 (host name, name) | Unique indexes on name and host name among environments not destroyed (see the [ERD](../erd/environments.md)) and a contract test where two creates race for the last name |
| D1 | Two filtered unique indexes: at most one running and at most one waiting deployment per environment |
| D7, X2 (limit) | A serialised capacity check in one transaction, using the counting rule of the ERD (section 5), with a contract test of two racing starts |
| D4 | A golden-file test of the renderer for every setting it knows, and a test that each setting outside its list makes the rendering fail |
| D5 | A test that no operation, log, event, stored rendering, stored log tail or failure summary contains a secret value, including an engine output that echoes one in each of those forms and one split across two chunks of a live stream |
| E4, E5, M1, M2, M3 | The module manifest's `jobs` entries, checked by the manifest checks, and tests of each job against the engine adapter replaced by recorded answers |
| E8 | Domain and acceptance tests: slots matched by name, refused for a retired, lower or incompatible version, one-time steps run again, the record shows both versions |
| E1, E3, E6, E7, L1–L5, D2, D3, D6, D8, D9 | Domain and acceptance tests of the module, with the engine and the SQL database admin replaced by fakes, plus one smoke test against a real engine |
| K1 | The module's Contracts tests |
| X1 | The `version` column and the platform's idempotency support (see the ERD, section 2), and the black-box conformance suite for concurrency and idempotency |
| Permissions, events | The module manifest, validated by the manifest checks |
