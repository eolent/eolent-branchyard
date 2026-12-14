# PRD: Sources

- **Module:** `sources`
- **Status:** Draft
- **ERD:** [Sources](../erd/sources.md)
- **Date:** 2026-12-09, amended 2026-12-14 (target branch and draft flag in the contract, the clone credential lookup K6)
- **Depends on:** nothing in Branchyard (see [the module map](../modules.md))
- **Used by:** `environments`, which resolves a pull request or a branch to the repository address, branch and commit it deploys; and add-ons through the published Contracts package, for example the reviews add-on ([eolent-branchyard-reviews](https://github.com/eolent/eolent-branchyard-reviews)), which reads pull requests and clones a project to review it.

## 1. Purpose

A person who wants to test a change needs to see the open pull requests of several repositories in one place, and the rest of Branchyard needs a trustworthy answer to "which commit does this pull request point at, in which repository". `sources` is the only module that talks to code hosts. It keeps a fresh copy of the **metadata** of the repositories Branchyard follows and of their open pull requests (never code, never diffs), and offers it to other modules through a small contract.

## 2. Users

| Who | What they do |
|---|---|
| Administrator | Connects a code host, picks the repositories (projects) to follow, switches polling off for a host or a repository |
| Tester, developer, viewer | Browse and search open pull requests; open one at the code host from its link; refresh a repository when they cannot wait |
| The poll job | Keeps the copy fresh; acts as the system, not as a person |
| `environments` | Looks pull requests and branches up through the module's Contracts |

## 3. Concepts

- **Source.** One account on a code host: its kind (`bitbucketServer` first, `github` later), a display name, the host's base address, the authentication scheme, a user name and a password stored as a secret. **Several sources are supported** (decided 2026-12-09).
- **Project.** One repository on a source, identified by the host's own key and name (for Bitbucket Server a project key and a repository slug). It is **followed** or not; only followed projects are polled.
- **Pull request.** An open (or once-open) pull request of a project, with its number, title, author's display name, source branch, target branch, head commit, state, whether it is a **draft** (where the host says, R9) and a link to the host. A pull request from a **fork** (its source branch lives in a different repository than its target) is listed and flagged, because Branchyard does not deploy code of repositories it does not follow.
- **Poll.** One run of the job that asks every active source for the open pull requests of its followed projects.
- **Code host client.** The code in this module that speaks a code host's own interface (its REST API). One implementation per product, behind one interface, so the rest of the module never sees a product's wire format. It runs inside the application, started by the poll job; no other program is involved.

## 4. Requirements

### Sources

- **S1.** An administrator can create a source with a kind, a display name, a base address and a credential. The base address is an absolute `https` address (an `http` address only when the installation allows it by a setting). The credential is stored **encrypted by the platform's secret mechanism, one value per source**, written but **never read back by a person**, and by another module **only through the clone credential lookup of K6**: it is never returned by any operation or any other lookup, written to a log or an audit entry, or carried in an event. It is decrypted in two places only, at the moment it is needed, and not kept: by the code host client when it makes a call (H3), and by the clone credential lookup when it answers (K6). (Eolent's secret settings are one value per declared name, so a value per record is an encrypted column, as the webhooks module does for a subscription's signing secret, see [ADR 0021](https://github.com/eolent/eolent/blob/main/docs/adr/0021-webhooks-in-and-out.md).)
- **S2.** A source's display name is unique, and so is the pair of kind and base address, regardless of upper and lower case.
- **S3.** An administrator can ask a source to **test its connection**. The operation changes nothing, and answers success or a stable error code (unreachable, refused, unauthorised); it never echoes the credential.
- **S4.** A source can be deactivated and reactivated. A deactivated source is not polled; its projects and pull requests stay readable. Reactivating it resumes polling when it still has a credential; when its credential was cleared (S6) it becomes `needsCredential`, and polling resumes only after the credential is entered.
- **S5.** A source shows when it was last polled, whether the last poll succeeded and, after a failure, a short summary of the error (without the credential). It also shows how many polls in a row failed.
- **S6.** The stored credential is sent to the address of the source, so **changing the address or the user name clears the credential**: the administrator must enter it again, and until then the source is not polled and its state is `needsCredential`, which says why. Every change of the address is an audited change, with the old and the new address. An installation **must set a list of allowed host names before the first source can be created**: a source whose address names a host outside the list is refused, and with an empty list no source can be created. (The list is the remedy for the exception of H8, and it has no permissive default.)

### Projects

- **P1.** An administrator can list the repositories that a source offers (not stored) and add chosen ones as projects. A repository is added at most once per source: the host's key and the repository's name, compared without regard to case, identify it; the display name does not matter.
- **P2.** A project carries the display name, the default branch, the clone address and the browse address. The poll refreshes the default branch and the display name. The clone address and the browse address follow the rules of a source's address (S1, S6): an absolute `https` address (`http` only when the installation allows it), naming one of the installation's allowed host names, with no user name, password, query or fragment in it.
- **P3.** A project can be followed or not followed. **A project is followed when it is added, unless the request says otherwise** (decided 2026-12-11). Following can be switched at any time; not following keeps everything already stored and stops polling it. A reactivated project is not followed until asked.
- **P4.** A project is deactivated, not deleted, when it is no longer wanted; a deactivated project is not polled and cannot be followed until it is reactivated.

### Pull requests

- **R1.** The poll job refreshes the open pull requests of every followed, active project of every active source, every two minutes, only on working days between 06:00 and 22:00 (Berlin time). The schedule is declared in the module's manifest: the cron `*/2 6-21 * * 1-5` in `Europe/Berlin` with the platform's `workingDays` calendar, so the last run of a day is at 21:58 and public holidays are not excluded (the built-in calendars cover Czechia and the United States only; a Germany calendar would be an application calendar).
- **R2.** A pull request seen for the first time is stored. A known one is updated when its title, branches, head commit, state or draft flag (R9) changed. One that is no longer open at the host takes the state the host reports (`merged` or `declined`), or `gone` when the host cannot say; it is kept, never deleted.
- **R3.** The poll is safe to run twice at the same time and to repeat: a pull request is identified by its project and its number, the database refuses a second row for the same pair, and a second run changes nothing the first did not.
- **R4.** One failing source or project does not stop the poll of the others. Its failure is recorded as in S5 and on the project, and the next poll tries again.
- **R5.** A pull request whose source branch lives in another repository than its target is marked as **from a fork**. When the host does not say where the source branch lives, the pull request is **also marked as from a fork** (the safe answer: code of an unknown repository is never deployed). The list shows the mark; the contract tells consumers.
- **R6.** The list of pull requests can be filtered by project, by state (open by default), by text in the title, the branch names or the author, and is ordered by the host's last update, newest first. The state filter takes one or more states, and naming none (an empty list) means every state. As in every Eolent list, **a blank filter value or a blank text search is refused with a 400** rather than ignored (decided 2026-12-11, following the platform's list conventions).
- **R7.** A person with the right can **refresh** one project or one source at once. The refresh of a project counts as a refresh of its **source**, because the limits of the host are the source's: a refresh of a project or a source is refused with a clear message when the source was last polled, by the schedule or by a refresh, less than ten seconds ago.
- **R8.** Only metadata is stored: no source code, no diffs, no comments. The author's name is personal data of the code host's users: it is marked as sensitive and no event carries it.
- **R9.** **Drafts.** Where the host reports whether a pull request is a draft (Bitbucket Data Center 8.18 and later; Data Center is the later name of the product H6 calls Bitbucket Server, read by the same client; the first version with drafts is taken from the vendor's documentation and confirmed with a recorded answer, as question 2 says), the pull request records it. Where the host does not (Bitbucket Server 4.4.1 up to 8.17, which have no drafts), the flag is **unknown** (null), never `false`, so a consumer can tell "not a draft" from "the host cannot say". A host that starts reporting drafts after an upgrade fills the flag at the next poll.

### Reaching the code host

The code hosts Branchyard has to support are **old, self-hosted Bitbucket Server installations**, behind a private network. They have **no webhooks**, and an old one may have **no personal access tokens** (only a user name and password), so polling is the only way to learn of a change, and the module has to cope with an old interface.

- **H1.** The module learns of pull requests **only by asking the host** (polling, R1) from inside the application, through the code host client. No program outside the application posts pull requests into Branchyard, and the code host is never asked to call Branchyard: the application server reaches the host over the private network, and nothing inbound is needed.
- **H2.** The client is the **only code** that knows a product's wire format: its addresses, its paging, its field names and its authentication. Everything else in the module (the poll, the lookups, the screens) works with the module's own types. Adding a product means writing one client, nothing else.
- **H3.** **Authentication** in v1 is **`basic`** (a user name and a password; decided 2026-12-09, because the servers to support are very old and have no tokens). The scheme is a property of the source, so `bearer` (a token) can be added with the same interface when a server that has tokens is added. The user name is stored with the source; the password is the secret of S1. The client builds the authorisation of each request from them and never logs, returns or stores it anywhere else. (The clone credential lookup of K6 is the only other code that reads the password.)
- **H4.** Every call has a **time limit** and a **limit on how often it is repeated**; only a request that reads is ever repeated, and not more than the platform's rule says. A host that fails repeatedly is **not called for a while** (a circuit that opens), so a host that is down does not hold up every poll for its full time limit. Redirects are not followed. These are the platform's rules for calls to outside services, applied here and not rewritten.
- **H5.** **Failures have stable names.** The client reports one of: `unreachable` (nothing answers: the network path, the VPN or the host is down), `refused` (the host answers and refuses the connection), `unauthorised`, `notFound`, `rateLimited`, `unsupportedAnswer` (the host answered something the client cannot read) and `failed` (anything else). The name, never the host's text, goes into the record of S5 and into a log line (with the address without its query, the project, the status and the time taken). A host that is **unreachable for hours** (a reboot, the tunnel down) is normal: the polls of that source fail with `unreachable`, nothing else is affected, and the next poll after it returns catches up completely, because a poll reads the whole current list and not a list of changes.
- **H6.** **Old servers.** The **oldest version to support is Atlassian Bitbucket Server 4.4.1** (decided 2026-12-09); newer servers are read by the same client. The client reads the answers of 4.4.1 and of newer versions, tolerates fields it does not know, and accepts the known differences between versions (for example a field that was renamed: the head of a branch is called `latestChangeset` in 4.x and `latestCommit` in 5.x and later, and the client reads either). A server **older than 4.4.1** is refused at the connection test (S3) with `unsupportedAnswer`. A 4.4.1 server has no personal access tokens and no webhooks, which is why H1 and H3 are as they are. Which versions are supported is **recorded in the source** when its connection is tested (S3) and stated by the module's documentation; an answer outside what the client can read fails that project's poll with `unsupportedAnswer`, never silently with partial data.
- **H7.** **Load is bounded.** A poll asks the host for the open pull requests of one project in pages, with a limit on the number of requests per source and poll (a setting). A pull request that is no longer in the list is asked for **individually** to learn what became of it (R2); a poll that would exceed the limit stops and leaves the rest of the projects with their older `lastPolledAt` (no separate state is kept); the next run starts with the projects polled least recently.
- **H8.** **Private addresses.** The platform refuses calls to private addresses, which protects against a tenant making the application call an internal service. The code hosts here **are** on a private network, so the code host client is registered **with** the platform's address check and the operator **lists the host's network** for that one client (`Eolent:OutgoingAddresses:Clients:Sources.CodeHost:AllowedNetworks`, [Eolent ADR 0025](https://github.com/eolent/eolent/blob/main/docs/adr/0025-private-networks-for-outgoing-calls.md); decided 2026-12-11, replacing an earlier plan to register the client without the check). The check stays for everything else: the connection is pinned to the address that passed, loopback, link-local and the cloud metadata addresses are refused whatever the list says, and `https` is required outside Development (so `Sources.AllowInsecureHttp` has effect in Development only). **Two further protections remain:** the address of a source can be set only with the permission to create or change a source (an administrator), and only to a host name on the installation's **required list of allowed host names** (S6). **The residual risk is stated, not hidden:** an administrator who adds a host name to the list, or points a source at an allowed host that is itself unsafe, sends the stored user name and password there on the next poll, as far as that host is inside a listed network or public. S6 limits the damage (the credential is cleared when the address changes, and the change is audited with the old and the new address), but cannot remove it.
- **H9.** **The client is tested without the host.** It is tested with answers recorded from a real host of each supported version (with credentials and personal data removed) in place of the network, one test per failure of H5 and one per difference between versions of H6, and one smoke test against a real host before a release.

### Contract offered to other modules

- **K1.** The Contracts offer, for projects and for pull requests: **get by id**, **get many by ids** and **search** (and K5). Every result carries its **state**: for a project, whether it is active or deactivated; for a pull request, whether it is open, merged, declined or gone (a pull request has no separate "active" flag: it is current exactly while it is `open`).
- **K2.** A pull request lookup returns what a consumer snapshots: the project's clone address and display name, the source branch, the **target branch**, the head commit, the number, the title, the state, whether it is from a fork, whether it is a **draft** (true, false or unknown, R9), and the source's kind. Nothing else is promised.
- **K3.** A **branch lookup** (project and branch name) asks the code host at that moment, not the stored copy, and answers the branch's head commit, or a stable error code when the branch does not exist or the host cannot be reached.
- **K4.** A credential never leaves the module, with **one exception, K6**: no other lookup returns it, no operation of the API returns it, and no other module reads the stored secret.
- **K5.** A **resolve by key** lookup answers a project from its host key and repository key, and optionally the source's display name. When more than one project matches and no source name was given, it answers a stable error `ambiguous` (never an arbitrary one of them); with the source's name it answers exactly one or none. A template names its repositories this way, so it can be written by a person and resolved to ids when it is published.
- **K6.** A **clone credential lookup** answers, for one project, what is needed to **clone** it at that moment: the clone address, the user name and the password of its source (decided 2026-12-14, for a consumer that reads a project's code without the container engine, such as the reviews add-on). It is the only way a credential leaves the module, and it is narrow:
  - it answers only for an **active** project of an **active** source that has a credential; otherwise a stable error (`notFound`, `inactive`, `needsCredential`);
  - it answers only when the clone address is on **the source's own host**: the same scheme rule as the source (`https`, or `http` only when the source's own address uses `http`, which S1 allowed), the **same host name** compared without regard to case, the **same port** (the scheme's default port when none is written), and no user name or password in the address. So the stored credential is never handed out for another host, or another service on the same machine, than the one it was entered for (S6); otherwise `hostMismatch`;
  - the answer is a value the caller holds for one use and drops; the module does not cache it, and it is never part of an API operation, a screen, a log line, an audit entry's values or an event;
  - every answer is **audited before the value is returned**: the entry (the project's id, the consumer's stated purpose and the time, never the value) is committed first, and when it cannot be committed the lookup fails and hands nothing out. The platform's audit entry also records **the caller**, as every entry does: the person on whose behalf the consumer asked, or the system actor of a job. The purpose is what the consumer says; the caller is what the platform knows. So an administrator can see who cloned what. A **refusal** hands nothing out and writes no audit entry; a `hostMismatch` is logged as a warning with the project's id, because it points at a wrong clone address. That a caller learns from a refusal whether a project exists and is active is accepted: only code inside the application can call the lookup (next point), and it can read the same through K1;
  - **who may call it:** like every lookup of the Contracts, it is an in-process call with **no API operation and no permission of its own**. The boundary is the installation, which decides which modules and add-ons it composes into its host (ADR 0009 of Eolent: modules trust each other's Contracts); the permission that matters is the consumer's own, checked by the consumer before it asks (for the reviews add-on, the right to start a review). A module that should not see credentials is one the installation does not install;
  - the account's rights at the host are the installation's choice: Branchyard cannot check that the source's account can only read, and the documentation of an installation that uses K6 says it should.

### Concurrency and repeats

- **X1.** A change to a source, a project or a pull request needs the record's version (an `If-Match` precondition), and a stale version is refused. Creating a source or a project can be repeated safely with the same `Idempotency-Key` header, as in Eolent's [API conventions](https://github.com/eolent/eolent/blob/main/spec/api-conventions.md) (section 7): the same key and body return the first result.

## 5. Lifecycles

| Entity | States | Transitions |
|---|---|---|
| Source | active, needsCredential, deactivated | active ⇄ deactivated; active → needsCredential when the address or the user name changes (S6); needsCredential → active when a credential is entered; needsCredential → deactivated, and deactivated → needsCredential when the credential is still missing (reactivating a source **never** makes it `active` without a credential: a deactivated source reactivates to `active` only if it has one) |
| Project | active, deactivated | active ⇄ deactivated |
| Project (following) | followed, not followed | either way, while the project is active |
| Pull request | open, merged, declined, gone | open → merged, declined or gone (R2). Back to open from **each** of merged, declined and gone, whenever the host lists the pull request as open again (a reopened one, or one that was only unreachable); the closing time is cleared. No other transitions |

## 6. Permissions

| Permission | Allows |
|---|---|
| `Sources.CodeHosts.Read` / `Create` / `Update` / `Deactivate` | sources (the credential can be set or replaced with `Update`, never read) |
| `Sources.CodeHosts.TestConnection` | S3 |
| `Sources.Projects.Read` / `Create` / `Update` / `Deactivate` | projects, including following and not following |
| `Sources.Projects.Discover` | list what a source offers (P1) |
| `Sources.PullRequests.Read` | the list and one pull request |
| `Sources.PullRequests.Refresh` | R7 |

There is no row-level restriction: whoever may read pull requests reads all stored ones. The viewer and tester roles get the three `Read` permissions and `Refresh`; the administrator gets all.

## 7. Events

`sources.source.created`, `.updated`, `.deactivated`, `.reactivated`; the same four for `sources.project`; `sources.pull-request.created`, `.updated` (the head commit, the branches or the state changed; a change that only moves the host's last update time, such as a comment, reorders the list and is not an event), `.closed` (it stopped being open). An event carries the id, the project's id, the number and, for the head commit change, the new commit; `.updated` also carries the draft flag (R9), so a consumer learns that a draft became ready. A change of the draft flag alone is an `.updated` event. It never carries a title or an author's name.

## 8. Out of scope for v1

- Code hosts other than Bitbucket Server. The code host client is an interface with one implementation per product (H2), so GitHub is an addition, not a change.
- Webhooks from the code host: the supported hosts have none (H1), so polling is the only source.
- Writing back to the code host: comments, build statuses, labels.
- **Reading the build status of a commit** (the checks a pull request's head passed or failed). A consumer that would wait for checks, such as the reviews add-on, does without it until it is added (decided 2026-12-14).
- Comments, reviews, diffs, files and commits of a pull request, and any git operation in this module. Cloning is done by the consumer: the container engine, or a consumer that uses the clone credential of K6.
- Deleting a source, a project or a pull request.

## 9. Open questions

1. **The platform's secret mechanism for a column.** *Answered in the first build:* Eolent's [ADR 0026](https://github.com/eolent/eolent/blob/main/docs/adr/0026-secrets-that-belong-to-a-record.md) (secrets that belong to a record): the kernel's `RecordSecret` protects the value under a purpose that names the module, the entity, the property and the record's id, the column is registered so the key-ring re-encryption reaches it, and the value is never returned, audited, logged or put in an event. The requirement (S1) did not depend on the answer. *(The earlier question whether a settings secret can be per source is answered: it cannot, a setting has one value per declared name.)*
2. **The exact answers of 4.4.1.** The oldest version is decided (H6). Its exact answers (field names, paging, the shape of a fork) are recorded from a real 4.4.1 server in the first build; this changes the client and its recorded fixtures, not the requirements.
3. **Rate limits of the code host.** Bitbucket Server answers per-repository pull request lists; with many followed projects, a poll every two minutes may need to be spread. Decided by measuring in the first build, not by this PRD; R1 only fixes the nominal interval.
4. **Pull requests to branches other than the default.** v1 lists all open pull requests of a followed project whatever their target.

## 10. Enforced by

| Requirement | Check |
|---|---|
| S2, P1 (at most once), R3 | Unique indexes (see the [ERD](../erd/sources.md)) and a contract test where two writers race |
| S1, K4, K6 | Architecture test that the module's Contracts expose no credential type other than the answer of K6; a test that no operation, log, audit entry or event carries the credential; tests of K6: each refusal, the same-host rule, and the audit entry without the value |
| S3, S4, S5, P2, P3, P4, R2, R4, R5, R6, R7, R8, R9 | Domain and acceptance tests of the module, with the code host client replaced by recorded answers |
| R1 | The module manifest's `jobs` entry, checked by `npm run validate` and the manifest checks, and a test of the poll against two sources, one of which fails |
| K1, K2, K5 | The module's Contracts tests |
| K3 | A test with the client replaced by a fake that answers found, missing and unreachable |
| H1, H2, H3, H4, H5, H6, H7, H9 | Tests of the code host client against recorded answers (H9), a test that the module's other code uses no product-specific type (an architecture test), and a test that no log line, record or event contains an authorisation value |
| H8, S6 | A test that the client is registered with the private-address check and a list of networks from configuration, that creating or changing a source needs the administrator permission, that changing the address or the user name clears the credential and writes an audit entry, and that a host name outside the list is refused, and that creating a source with an empty list is refused |
| X1 | The black-box conformance suite for concurrency and idempotency |
| Permissions, events | The module manifest, validated by the manifest checks |
