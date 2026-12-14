# Branchyard

On-demand environments to test open pull requests of several projects **together**. Branchyard lists the open pull requests of your repositories, lets a person create an environment from a template, pick per component which branch runs there, and deploy it on one server. It is built on [Eolent](https://github.com/eolent/eolent), and this repository is also the story of how: see [docs/building-on-eolent.md](docs/building-on-eolent.md).

> **Status: planning and first build.** Nothing is released. The design is in [docs/design.md](docs/design.md).

## What it is

- A web application (an Eolent .NET API and React web) that holds the decisions: pull requests, templates, environments, who may do what, expiry, audit.
- Driven through an engine, [Komodo](https://komo.do/) (a separate GPL-3.0 program that Branchyard only calls over its HTTP API), that clones repositories at a commit and runs one Docker Compose file per environment.
- One server, reachable only from the addresses you allow. Environments contain builds that are not public, so Branchyard is built to sit on a private network.

## Layout (grows with the milestones)

| Path | What |
|---|---|
| `docs/start-a-branch.md` | How to run a branch or pull request as an environment (for the people who use Branchyard) |
| `docs/design.md` | The design |
| `docs/modules.md` | How the application is divided into modules |
| `docs/prd/`, `docs/erd/` | The product requirements and the data design of each module (added module by module) |
| `docs/building-on-eolent.md` | The build journal: per change, what Eolent gave for free and what had to be written |
| `host/` | Scripts that turn any Ubuntu server into a Branchyard host: Docker, firewall rules, the engine, the proxy, the shared database, backups |
| `src/`, `tests/` | The application: the host and one folder per module (the architecture tests apply Eolent's layer rules) |
| `web/` | The React web project on the Eolent kit |
| `deploy/` | The application's own deployment kit from the Eolent template (compose, backup and restore); distinct from `host/`, which prepares the server |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Every commit is signed off. Licence: Apache-2.0.
