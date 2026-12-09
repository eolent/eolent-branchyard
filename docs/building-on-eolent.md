# Building Branchyard on Eolent

This is the journal of how Branchyard is built on top of [Eolent](https://github.com/eolent/eolent). Every change that adds code, scripts or infrastructure adds an entry with three parts (a change that only adds or edits documents, such as the module map, a PRD or an ERD, needs none; the documents are the record):

- **What Eolent gave for free**: entities, permissions, audit, jobs, generated screens, settings, anything we did not have to write.
- **What we had to write**: the code that is Branchyard's own.
- **Gaps**: what was missing, rough or surprising in Eolent, each filed as an issue on the Eolent repositories with a link. A gap is described with the public example template, never with a private installation's details.

Entries are written from what the change makes public: the merged code, the design document and the filed issues.

## Entry 0: the repository and its guard rails

- **What Eolent gave for free:** the contribution rules (DCO sign-off), the code-review standards (`.reviewbot.yaml` points at the hub's rules), the repository security settings used by the other Eolent repositories, and the outside-contributor handling of the review bot.
- **What we had to write:** a "Leak check" workflow. This repository is public and sits next to a private one that holds an installation's details; the check fails a pull request that contains internal names, and fails closed for pull requests from forks (which get no secrets) until a maintainer runs the maintainer workflow. Dependabot's pull requests get no Actions secrets either, so they take the same maintainer route (or the denylist can be stored as a Dependabot secret too).
- **Gaps:** none filed yet. To verify with the first outside pull request: that the commit status the maintainer workflow posts satisfies the required check next to the failed check run of the fork's own run.

## Entry 1: the host

- **What Eolent gave for free:** nothing, and that is the honest answer: preparing a server is outside what an application framework does. The constraints Eolent's own deployment notes already state (a private network, no secrets in the repository, secrets in a file readable by root only until Eolent has secret settings) are followed as they are.
- **What we had to write:** `host/10-setup-host.sh`, which turns an Ubuntu 24.04 machine into a Branchyard host (Docker with its data on a separate data disk, unattended upgrades), and a CI check for the scripts. The boundary is deliberate: this repository starts at "a machine with a data disk"; creating the machine, its network and its access rules is the installer's job, so nothing here is tied to one cloud.
- **Gaps:** none filed. Worth watching: the application will need the host's limits (the running cap), which is a setting Eolent's settings module should carry rather than a constant.
