# Branchyard.Templates.Contracts

The types that other [Branchyard](https://github.com/eolent/eolent-branchyard) modules and add-ons use of the `templates` module (the descriptions of the systems Branchyard can run), and nothing else of it:

- `ITemplateLookup`: a template by id, by many ids or by search, and the template's **current** host-name pool (`GetHostNamesAsync`). The pool is not frozen with a version: a caller that chose a name keeps the name it chose.
- `ITemplateVersionLookup`: a published or retired version by id (`GetAsync`), and the published, not retired, versions of a template, highest number first (`ListPublishedAsync`). A draft is never offered, and the answer for a published version never changes while the version exists.
- `TemplateVersionInfo` and `VersionDefinition`: the normalised definition of a version, the database and the components in start order. A build component carries the id of its `sources` project and the key as written; an image component carries its image. Ports, exposure, one-time flag, limits, environment settings (placeholders still in them) and the names a component waits for are in it too. The text of the definition and the host-name pool are not.

The package has no dependency. A module that uses it lists `templates` under `dependencies` in its manifest and keeps only ids of this module in its own tables ([Eolent ADR 0009](https://github.com/eolent/eolent/blob/main/docs/adr/0009-cross-module-references.md)). A document that must not change after it is issued takes a snapshot of what it needs from a version.

Licence: Apache-2.0.
