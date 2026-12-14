# Branchyard.Sources.Contracts

The types that other [Branchyard](https://github.com/eolent/eolent-branchyard) modules and add-ons use of the `sources` module (code hosts, repositories and open pull requests), and nothing else of it:

- `IProjectLookup`: a repository by id, by many ids, by search, or by its host key and repository key (`ResolveByKeyAsync`, which answers `Ambiguous` instead of picking one).
- `IBranchLookup`: the head commit of a branch, asked of the code host at that moment (`BranchHeadResult`: found, project not found, branch not found, or the host failed with a stable code).
- `IPullRequestLookup`: a pull request by id, by many ids, or by search (project, state, text). `PullRequestInfo` carries what a consumer snapshots: the clone address, the source branch, the target branch, the head commit, the number, the title, the state, whether it is from a fork, whether it is a draft (`null` when the host does not report drafts), and the kind of source.
- `ICloneCredentialLookup`: the clone address, user name and password of one active project, for a consumer that clones it itself (for example to review its code). It is the only way a credential leaves the module: it answers only when the clone address is on the source's own host, nothing is cached, every answer is audited with the project and the stated purpose (never the value), and `CloneCredential.ToString()` leaves the password out. Hold the answer for one use and never log, store or send it. Use a code host account that can only read.

The package has no dependency. It carries no wire format of a code host and no credential outside `ICloneCredentialLookup`, and a test of the module checks that. A module that uses it lists `sources` under `dependencies` in its manifest and keeps only ids of this module in its own tables ([Eolent ADR 0009](https://github.com/eolent/eolent/blob/main/docs/adr/0009-cross-module-references.md)).

Published on nuget.org as `Branchyard.Sources.Contracts`; how it is released: [docs/releasing.md](https://github.com/eolent/eolent-branchyard/blob/main/docs/releasing.md).

Licence: Apache-2.0.
