// The Templates screen on the kit's list page: the list of templates, the dialog that creates one with its host-name pool, and the open template as a record section with its versions: start a draft, edit its text, see its errors and components, publish, retire or discard.
import { useCallback, useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, RecordLink, RecordSection, declaredColumns, useAsk, useCreateRequest, useDate, useListPage, useT } from "@eolent/shell";
import type { FieldSpec } from "@eolent/shell/forms";
import { FormActions } from "@eolent/shell/forms";
import { useChange, useResource } from "@eolent/shell/data";
import { Badge, Button, Dialog, EmptyState, FormField, Heading, Input, Select, Spinner, Stack, Table, TableBody, TableCell, TableHead, TableHeader, TableRow, Text, Textarea } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";
import type { operations } from "../../generated/schema.d.ts";
import { CodeBlock } from "./code-block.tsx";
import { lists } from "../../generated/lists.ts";

type TemplateRow = operations["templatesTemplatesList"]["responses"][200]["content"]["application/json"]["items"][number];
type TemplateResponse = operations["templatesTemplatesGet"]["responses"][200]["content"]["application/json"];
/** The template as the record section shows it: the host-name pool as one text of names, the way the read view shows a value. */
type TemplateRecord = Omit<TemplateResponse, "hostNames"> & { readonly hostNames: string };

const knownStates = new Set(["draft", "published", "retired"]);

export function TemplatesPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const [creating, setCreating] = useState(false);
  useCreateRequest(() => {
    setCreating(true);
  });
  const declared = lists["/api/v1/templates"];
  // The columns keep one identity while what they read stays the same, as useListPage asks.
  const columns = useCallback(
    (open: (id: string) => void) =>
      declaredColumns<TemplateRow>(declared, [
        {
          id: "name",
          header: t("templates.field.name"),
          hideable: false,
          cell: (template) => (
            <RecordLink
              base="/templates"
              id={template.id}
              variant="ghost"
              size="sm"
              onSelect={() => {
                setCreating(false);
                open(template.id);
              }}
            >
              {template.name}
            </RecordLink>
          ),
        },
        { id: "status", header: t("templates.field.status"), cell: (template) => <Badge>{t(`templates.status.${template.status === "active" ? "active" : "inactive"}`)}</Badge> },
        { id: "hostNames", header: t("templates.field.versions"), cell: (template) => String(template.hostNames.length) },
        { id: "createdAt", header: t("templates.field.created"), cell: (template) => date(template.createdAt) },
      ]),
    [declared, t, date],
  );
  const createButton = (
    <Allowed permission="Templates.Templates.Create">
      <Button
        onClick={() => {
          setCreating(true);
        }}
      >
        {t("templates.new")}
      </Button>
    </Allowed>
  );
  return useListPage<TemplateRow, (typeof declared.sortable)[number], (typeof declared.filterable)[number]>({
    title: t("templates.title"),
    sortable: declared.sortable,
    filterable: declared.filterable,
    base: "/templates",
    deps: [client],
    load: (query, signal) => client.get("/api/v1/templates", { query: { limit: 25, ...(query.cursor === undefined ? {} : { cursor: query.cursor }) }, sort: query.sort, signal }),
    columns,
    getRowId: (template) => template.id,
    empty: { none: t("templates.none"), action: createButton },
    actions: createButton,
    detail: (id, close, controls) => <TemplateDetail id={id} onChanged={controls.reload} onClose={close} />,
    dialogs: (controls) => (
      <Dialog
        open={creating}
        title={t("templates.new")}
        onClose={() => {
          setCreating(false);
        }}
      >
        <NewTemplate
          onClose={() => {
            setCreating(false);
          }}
          onCreated={(id) => {
            setCreating(false);
            controls.setSelected(id);
            controls.reload();
          }}
        />
      </Dialog>
    ),
  }).element;
}

/** The lines of a text area as a list: trimmed, blank ones dropped. */
const linesOf = (text: string): string[] =>
  text
    .split("\n")
    .map((line) => line.trim().toLowerCase()) // a pool holds lower-case names (PRD C1)
    .filter((line) => line !== "");

function NewTemplate(props: { readonly onClose: () => void; readonly onCreated: (id: string) => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [hostNames, setHostNames] = useState("");
  return (
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          void change
            .run(
              (idempotencyKey) =>
                client.post("/api/v1/templates", {
                  body: { name: name.trim(), description: description.trim() === "" ? null : description.trim(), hostNames: linesOf(hostNames) },
                  headers: { "Idempotency-Key": idempotencyKey },
                }),
              { create: true, success: t("templates.create.submit") },
            )
            .then((created) => {
              if (created !== undefined) props.onCreated(created.id);
            });
        }}
      >
        <Stack>
          <FormField htmlFor="tpl-name" label={t("templates.field.name")} error={change.fields.name}>
            <Input
              id="tpl-name"
              value={name}
              required
              onChange={(event) => {
                setName(event.target.value);
              }}
            />
          </FormField>
          <FormField htmlFor="tpl-description" label={t("templates.field.description")} error={change.fields.description}>
            <Input
              id="tpl-description"
              value={description}
              onChange={(event) => {
                setDescription(event.target.value);
              }}
            />
          </FormField>
          <FormField htmlFor="tpl-hosts" label={t("templates.field.hostNames")} error={change.fields.hostNames}>
            <Textarea
              id="tpl-hosts"
              value={hostNames}
              onChange={(event) => {
                setHostNames(event.target.value);
              }}
            />
          </FormField>
          {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
          <FormActions>
            <Button variant="outline" onClick={props.onClose}>
              {t("templates.close")}
            </Button>
            <Button type="submit" disabled={change.pending || name.trim() === ""}>
              {t("templates.create.submit")}
            </Button>
          </FormActions>
        </Stack>
      </form>
  );
}

/** One template as a record section: its name and state, Deactivate or Reactivate, its fields, and its versions (the draft first) as a related part. */
function TemplateDetail(props: { readonly id: string; readonly onChanged: () => void; readonly onClose: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const load = useCallback(
    async (signal: AbortSignal): Promise<TemplateRecord> => {
      const template = await client.get("/api/v1/templates/{templateId}", { path: { templateId: props.id }, signal });
      return { ...template, hostNames: template.hostNames.join(", ") };
    },
    [client, props.id],
  );
  const fields: readonly FieldSpec[] = [
    {
      name: "status",
      label: t("templates.field.status"),
      display: "badge",
      options: [
        { value: "active", label: t("templates.status.active") },
        { value: "inactive", label: t("templates.status.inactive") },
      ],
      tones: { active: "success" },
      readOnly: true,
    },
    { name: "name", label: t("templates.field.name"), required: true, maxLength: 100, formOnly: true },
    { name: "description", label: t("templates.field.description") },
    { name: "hostNames", label: t("templates.field.hostNames"), type: "textarea" },
  ];
  return (
    <RecordSection<TemplateRecord>
      load={load}
      title={(template) => template.name}
      fields={fields}
      stateField="status"
      update={{
        permission: "Templates.Templates.Update",
        // The pool is shown as one text and edited one name per line; a pool is replaced as a whole (the PATCH of the template), so it is sent only when it was changed.
        valuesOf: (template) => ({ name: template.name, description: template.description ?? "", hostNames: template.hostNames.split(", ").filter((name) => name !== "").join("\n") }),
        save: (template, changes) => {
          const { hostNames, ...rest } = changes;
          return client.patch("/api/v1/templates/{templateId}", {
            path: { templateId: template.id },
            headers: { "If-Match": ifMatch(template) },
            body: { ...rest, ...(hostNames === undefined ? {} : { hostNames: linesOf(hostNames ?? "") }) },
          });
        },
      }}
      actions={[
        {
          id: "deactivate",
          label: t("templates.deactivate"),
          permission: "Templates.Templates.Deactivate",
          shown: (template) => template.status === "active",
          run: (template) => client.post("/api/v1/templates/{templateId}/deactivate", { path: { templateId: template.id }, headers: { "If-Match": ifMatch(template) } }),
          success: t("templates.deactivate"),
        },
        {
          id: "reactivate",
          label: t("templates.reactivate"),
          permission: "Templates.Templates.Deactivate",
          shown: (template) => template.status !== "active",
          run: (template) => client.post("/api/v1/templates/{templateId}/reactivate", { path: { templateId: template.id }, headers: { "If-Match": ifMatch(template) } }),
          success: t("templates.reactivate"),
        },
      ]}
      related={[
        {
          id: "versions",
          title: t("templates.versions"),
          permission: "Templates.Templates.Read",
          render: (template, changed) => <Versions templateId={template.id} active={template.status === "active"} onChanged={changed} />,
        },
      ]}
      onChanged={props.onChanged}
      onClose={props.onClose}
    />
  );
}

/** The versions of a template (the draft first), the form that starts a draft, and the version that is open. */
function Versions(props: { readonly templateId: string; readonly active: boolean; readonly onChanged: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  // undefined: show the default version (the draft, else the newest); null: the person closed it.
  const [picked, setPicked] = useState<string | null | undefined>(undefined);
  const versions = useResource((signal) => client.get("/api/v1/templates/{templateId}/versions", { path: { templateId: props.templateId }, signal }), [client, props.templateId]);
  const items = versions.result.state === "done" ? versions.result.value.items : [];
  const defaultVersion = items.find((version) => version.state === "draft") ?? items.find((version) => version.state === "published") ?? items[0];
  // A picked version that is gone (discarded, or not in the list any more) falls back to the default; null is a close by the person.
  const pickedExists = typeof picked === "string" && items.some((version) => version.id === picked);
  const openVersion = picked === null ? undefined : pickedExists ? picked : defaultVersion?.id;
  const setOpenVersion = (id: string | undefined): void => {
    setPicked(id ?? null);
  };
  const reloadAll = (): void => {
    versions.reload();
    props.onChanged();
  };
  return (
    <Stack>
      {versions.result.state === "failed" ? <ProblemAlert problem={versions.result.problem} onRetry={versions.reload} /> : null}
      {versions.result.state === "loading" ? <Spinner label={t("shell.loading")} /> : null}
      {items.length === 0 && versions.result.state === "done" ? <EmptyState>{t("templates.noVersions")}</EmptyState> : null}
      {items.length === 0 ? null : (
        <Table aria-label={t("templates.versions")}>
          <TableHeader>
            <TableRow>
              <TableHead>{t("templates.col.version")}</TableHead>
              <TableHead>{t("templates.col.state")}</TableHead>
              <TableHead>{t("templates.col.errors")}</TableHead>
              <TableHead>{t("templates.col.created")}</TableHead>
              <TableHead>{t("templates.col.published")}</TableHead>
              <TableHead />
            </TableRow>
          </TableHeader>
          <TableBody>
            {items.map((version) => {
              const label = version.number === null || version.number === undefined ? t("templates.draft") : t("templates.versionNumber", { number: version.number });
              const isOpen = version.id === openVersion;
              return (
                <TableRow key={version.id} aria-selected={isOpen}>
                  <TableCell>{label}</TableCell>
                  <TableCell>
                    <Badge>{knownStates.has(version.state) ? t(`templates.state.${version.state}`) : version.state}</Badge>
                  </TableCell>
                  <TableCell numeric>{version.errorCount}</TableCell>
                  <TableCell>{date(version.createdAt)}</TableCell>
                  <TableCell>{version.publishedAt === null || version.publishedAt === undefined ? "" : date(version.publishedAt)}</TableCell>
                  <TableCell actions nowrap>
                    <Button
                      variant={isOpen ? "outline" : "ghost"}
                      size="sm"
                      onClick={() => {
                        setOpenVersion(isOpen ? undefined : version.id);
                      }}
                    >
                      {isOpen ? t("templates.close") : t("templates.open")}
                    </Button>
                  </TableCell>
                </TableRow>
              );
            })}
          </TableBody>
        </Table>
      )}
      {!props.active || items.some((version) => version.state === "draft") ? null : (
        <Allowed permission="Templates.Versions.Edit">
          <StartDraft templateId={props.templateId} versions={items} onDone={reloadAll} onOpen={setOpenVersion} />
        </Allowed>
      )}
      {openVersion === undefined ? null : <VersionDetail key={openVersion} id={openVersion} onChanged={reloadAll} onGone={() => {
          setPicked(undefined);
        }} />}
    </Stack>
  );
}

/** Starts the draft of a template (it has at most one): blank, from a text, or from a copy of a numbered version. */
function StartDraft(props: {
  readonly templateId: string;
  readonly versions: readonly { readonly id: string; readonly number?: number | null }[];
  readonly onDone: () => void;
  readonly onOpen: (id: string) => void;
}): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [text, setText] = useState("");
  const [copyFrom, setCopyFrom] = useState("");
  const numbered = props.versions.filter((version) => version.number !== null && version.number !== undefined);
  return (
    <form
      noValidate
      onSubmit={(event) => {
        event.preventDefault();
        void change
          .run(
            (idempotencyKey) =>
              client.post("/api/v1/templates/{templateId}/versions", {
                path: { templateId: props.templateId },
                body: { text: copyFrom === "" && text.trim() !== "" ? text : null, copyFromVersionId: copyFrom === "" ? null : copyFrom },
                headers: { "Idempotency-Key": idempotencyKey },
              }),
            { create: true, success: t("templates.startDraft") },
          )
          .then((created) => {
            if (created === undefined) return;
            props.onDone();
            props.onOpen(created.id);
          });
      }}
    >
      <Stack>
        {numbered.length === 0 ? null : (
          <FormField htmlFor="tpl-copy" label={t("templates.startDraft.copy")}>
            <Select
              id="tpl-copy"
              maxWidth="md"
              value={copyFrom}
              onChange={(event) => {
                setCopyFrom(event.target.value);
              }}
            >
              <option value="">{t("templates.startDraft.copyNone")}</option>
              {numbered.map((version) => (
                <option key={version.id} value={version.id}>
                  {t("templates.versionNumber", { number: version.number ?? 0 })}
                </option>
              ))}
            </Select>
          </FormField>
        )}
        {copyFrom === "" ? (
          <FormField htmlFor="tpl-draft-text" label={t("templates.startDraft.text")}>
            <Textarea
              id="tpl-draft-text"
              mono
              value={text}
              onChange={(event) => {
                setText(event.target.value);
              }}
            />
          </FormField>
        ) : null}
        {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
        <Stack direction="horizontal">
          <Button type="submit" disabled={change.pending}>
            {t("templates.startDraft")}
          </Button>
        </Stack>
      </Stack>
    </form>
  );
}

/** One version: its text (editable while it is a draft), its errors and components, and Publish, Retire or Discard. */
function VersionDetail(props: { readonly id: string; readonly onChanged: () => void; readonly onGone: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [ask, dialog] = useAsk();
  const [edited, setEdited] = useState<string | undefined>(undefined);
  const { result, reload } = useResource((signal) => client.get("/api/v1/template-versions/{versionId}", { path: { versionId: props.id }, signal }), [client, props.id]);
  if (result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (result.state === "failed") {
    return <ProblemAlert problem={result.problem} onRetry={reload} />;
  }
  const version = result.value;
  const draft = version.state === "draft";
  const versionTitle = version.number === null || version.number === undefined ? t("templates.draft") : t("templates.versionNumber", { number: version.number });
  const text = edited ?? version.text;
  const done = (): void => {
    setEdited(undefined);
    reload();
    props.onChanged();
  };
  const confirm = (key: "publish" | "retire" | "discard", run: () => Promise<unknown>, success: string): void => {
    ask({ title: t(`templates.version.${key}`), detail: t(`templates.confirm.${key}`), confirmLabel: t(`templates.version.${key}`), cancelLabel: t("templates.close"), destructive: key !== "publish" }, () => {
      void change.run(run, { success }).then((ok) => {
        if (ok === undefined) return;
        if (key === "discard") {
          props.onGone();
          props.onChanged();
          return;
        }
        done();
      });
    });
  };
  return (
    <Stack>
      <Heading level={4}>{versionTitle}</Heading>
      {dialog}
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
      {draft ? null : <Text>{t("templates.version.frozen")}</Text>}
      <CodeBlock
        id="tpl-version-text"
        label={t("templates.version.text")}
        title={versionTitle}
        value={text}
        previewLines={14}
        labels={{ expand: t("templates.codeBlock.expand"), copy: t("templates.codeBlock.copy"), copied: t("templates.codeBlock.copied"), done: t("templates.codeBlock.done") }}
        onChange={draft ? setEdited : undefined}
      />
      <Stack direction="horizontal">
        {draft ? (
          <Allowed permission="Templates.Versions.Edit">
            <Button
              disabled={change.pending || edited === undefined}
              onClick={() => {
                void change
                  .run(() => client.put("/api/v1/template-versions/{versionId}", { path: { versionId: version.id }, headers: { "If-Match": ifMatch(version) }, body: { text } }), { success: t("templates.version.saved") })
                  .then((ok) => {
                    if (ok !== undefined) done();
                  });
              }}
            >
              {t("templates.version.save")}
            </Button>
            <Allowed permission="Templates.Versions.Publish">
              <Button
                variant="outline"
                disabled={change.pending || edited !== undefined || version.errorCount > 0}
                onClick={() => {
                  confirm("publish", () => client.post("/api/v1/template-versions/{versionId}/publish", { path: { versionId: version.id }, headers: { "If-Match": ifMatch(version) } }), t("templates.version.published"));
                }}
              >
                {t("templates.version.publish")}
              </Button>
            </Allowed>
            <Button
              variant="destructive"
              disabled={change.pending}
              onClick={() => {
                confirm("discard", () => client.delete("/api/v1/template-versions/{versionId}", { path: { versionId: version.id }, headers: { "If-Match": ifMatch(version) } }), t("templates.version.discarded"));
              }}
            >
              {t("templates.version.discard")}
            </Button>
          </Allowed>
        ) : null}
        {version.state === "published" ? (
          <Allowed permission="Templates.Versions.Retire">
            <Button
              variant="destructive"
              disabled={change.pending}
              onClick={() => {
                confirm("retire", () => client.post("/api/v1/template-versions/{versionId}/retire", { path: { versionId: version.id }, headers: { "If-Match": ifMatch(version) } }), t("templates.version.retired"));
              }}
            >
              {t("templates.version.retire")}
            </Button>
          </Allowed>
        ) : null}
      </Stack>
      <Heading level={5}>{t("templates.version.errors")}</Heading>
      {version.errors.length === 0 ? (
        <Text>{t("templates.version.noErrors")}</Text>
      ) : (
        <Stack as="ul" aria-label={t("templates.version.errors")} gap="sm">
          {version.errors.map((error) => (
            <li key={`${error.path}:${error.code}`}>{`${error.path === "" ? "" : `${error.path}: `}${error.message}`}</li>
          ))}
        </Stack>
      )}
      {version.components.length === 0 ? null : (
        <>
          <Heading level={5}>{t("templates.version.components")}</Heading>
          <Stack as="ul" aria-label={t("templates.version.components")} gap="sm">
            {version.components.map((component) => (
              <li key={component.name}>{`${component.name} (${component.kind})${component.projectKey === null || component.projectKey === undefined ? "" : ` ${component.projectKey}`}`}</li>
            ))}
          </Stack>
        </>
      )}
      {version.digest === null || version.digest === undefined ? null : <Text>{`${t("templates.version.digest")}: ${version.digest}`}</Text>}
    </Stack>
  );
}
