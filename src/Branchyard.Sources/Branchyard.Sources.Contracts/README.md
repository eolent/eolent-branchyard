# Branchyard.Sources.Contracts

The types that other [Branchyard](https://github.com/eolent/eolent-branchyard) modules and add-ons use of the `sources` module (code hosts, repositories and open pull requests), and nothing else of it:

- `IProjectLookup`: a repository by id, by many ids, by search, or by its host key and repository key (`ResolveByKeyAsync`, which answers `Ambiguous` instead of picking one).
- `IBranchLookup`: the head commit of a branch, asked of the code host at that moment (`BranchHeadResult`: found, project not found, branch not found, or the host failed with a stable code).
- `IPullRequestLookup`: a pull request by id, by many ids, or by search (project, state, text). `PullRequestInfo` carries what a consumer snapshots: the clone address, the source branch, the head commit, the number, the title, the state, whether it is from a fork, and the kind of source.

The package has no dependency. It carries no credential and no wire format of a code host, and a test of the module checks that. A module that uses it lists `sources` under `dependencies` in its manifest and keeps only ids of this module in its own tables ([Eolent ADR 0009](https://github.com/eolent/eolent/blob/main/docs/adr/0009-cross-module-references.md)).

Licence: Apache-2.0.
