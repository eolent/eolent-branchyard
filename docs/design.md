# Branchyard design

Status: first draft, written before the application exists. It changes with the code.

## What problem it solves

A system is often several repositories (a database migrator, an API, a web front end). A change usually touches more than one, and each has its own pull request. To test "pull request 231 of the API with pull request 140 of the web" you need an environment that runs both branches together, with a database, at an address a tester can open. Branchyard makes that one action instead of a day of manual setup.

## Words

- **Source**: a code host account (Bitbucket Server first, GitHub later) that Branchyard polls.
- **Project**: a repository on a source.
- **Pull request**: an open pull request of a project, refreshed by polling.
- **Template**: a description of a system: its components, the order they start in, their settings, the shared database it needs.
- **Environment**: a named, isolated running copy of a template. Each component runs the default branch or a chosen pull request branch (its **slot**).
- **Engine**: the program that actually runs containers. Komodo.

## Architecture

- **The application** is an Eolent application: a .NET API and a React web. It stores sources, projects, pull requests, templates and environments, enforces roles (viewer, tester, admin), keeps an audit trail and runs the background jobs (poll, status sync, expiry, clean-up).
- **The engine** is Komodo, installed unmodified next to it. Branchyard drives it through its HTTP API behind an `IEnvironmentEngine` interface, so the engine can be replaced. Komodo's own UI is not published; an administrator reaches it through an SSH tunnel for diagnosis.
- **One Docker Compose file per environment** is rendered by Branchyard from the template and the chosen slots. The renderer writes only an allowlist of Compose settings and refuses privileged containers, host paths and the Docker socket, so a template cannot take over the server.
- **Traefik** is the reverse proxy, with one wildcard certificate; every exposed component gets `<component>-<environment>.<root domain>`.
- **A shared SQL Server** (when the template needs a database) holds one database and one login per environment, created and dropped by Branchyard itself; the administrator login never reaches Compose or the engine.

## Network and access

One virtual machine on a private network with an IP allow-list. Each environment gets its own Docker network with a fixed subnet; firewall rules in `DOCKER-USER` stop environment containers from reaching the cloud metadata endpoint, the host, Branchyard's and the engine's networks, and any tunnel to a private code host. The VM has no managed identity.

## Limits and clean-up

A cap on running environments, expiry counted in workdays (with a grace period), start and stop, destroy, an orphan report and docker pruning, and a schedule that switches the VM off outside working hours.

## Order of work

1. Infrastructure by hand: the VM, the engine, the proxy, the firewall rules, one environment put together manually, measured.
2. The application skeleton and pull request collection.
3. Templates, the Compose renderer and the engine adapter.
4. Environments end to end.
5. Limits and expiry.
6. Follow mode (redeploy when a followed pull request moves) and optional feedback to the code host.

Each step is a pull request in this repository with its entry in [the build journal](building-on-eolent.md).
