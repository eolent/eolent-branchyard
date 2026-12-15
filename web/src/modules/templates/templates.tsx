// The Templates screen: the list of templates, the form that creates one with its host-name pool, and the detail of one with its versions: start a draft, edit its text, see its errors and components, publish, retire or discard.
import { useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, RecordLink, useAsk, useCreateRequest, useDate, useGridLabels, useSelectedRecord, useT } from "@eolent/shell";
import { useChange, useList, useResource } from "@eolent/shell/data";
import { Badge, Button, DataGrid, EmptyState, FormField, Input, LoadMore, Page, Section, Select, Spinner, Stack, Textarea, Toolbar } from "@eolent/ui";
import type { GridColumn } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";

const knownStates = new Set(["draft", "published", "retired"]);

export function TemplatesPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const labels = useGridLabels();
  const [selected, setSelected] = useSelectedRecord("/templates");
  const [creating, setCreating] = useState(false);
  useCreateRequest(() => {
    setCreating(true);
  });
  const list = useList((cursor, signal) => client.get("/api/v1/templates", { query: { limit: 25, ...(cursor === undefined ? {} : { cursor }) }, signal }), [client]);
  type Row = (typeof list.items)[number];
  const columns: GridColumn<Row>[] = [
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
            setSelected(template.id);
          }}
        >
          {template.name}
        </RecordLink>
      ),
    },
    { id: "status", header: t("templates.field.status"), cell: (template) => <Badge>{t(`templates.status.${template.status === "active" ? "active" : "inactive"}`)}</Badge> },
    { id: "hostNames", header: t("templates.field.versions"), cell: (template) => String(template.hostNames.length) },
    { id: "created", header: t("templates.field.created"), cell: (template) => date(template.createdAt) },
  ];
  const detail = creating ? (
    <NewTemplate
      onClose={() => {
        setCreating(false);
      }}
      onCreated={(id) => {
        setCreating(false);
        list.reload();
        setSelected(id);
      }}
    />
  ) : selected === undefined ? null : (
    <TemplateDetail
      key={selected}
      id={selected}
      onChanged={list.reload}
      onClose={() => {
        setSelected(undefined);
      }}
    />
  );
  return (
    <Page title={t("templates.title")} detail={detail}>
      <Toolbar>
        <Allowed permission="Templates.Templates.Create">
          <Button
            onClick={() => {
              setSelected(undefined);
              setCreating(true);
            }}
          >
            {t("templates.new")}
          </Button>
        </Allowed>
        <Button variant="outline" onClick={list.reload}>
          {t("templates.reload")}
        </Button>
      </Toolbar>
      {list.problem === undefined ? null : <ProblemAlert problem={list.problem} onRetry={list.reload} />}
      <DataGrid
        columns={columns}
        rows={list.items}
        getRowId={(template) => template.id}
        labels={labels}
        selectedId={selected}
        loading={list.loading}
        empty={list.problem === undefined ? <EmptyState>{t("templates.none")}</EmptyState> : undefined}
      />
      <LoadMore hasMore={list.hasMore} loading={list.loading} onMore={list.more} label={t("templates.more")} loadingLabel={t("shell.loading")} />
    </Page>
  );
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
    <Section
      title={t("templates.new")}
      actions={
        <Button variant="outline" size="sm" onClick={props.onClose}>
          {t("templates.close")}
        </Button>
      }
    >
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
          <Button type="submit" disabled={change.pending || name.trim() === ""}>
            {t("templates.create.submit")}
          </Button>
        </Stack>
      </form>
    </Section>
  );
}

/** One template: its state, Deactivate or Reactivate, its versions (the draft first) and the version that is open. */
function TemplateDetail(props: { readonly id: string; readonly onChanged: () => void; readonly onClose: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [openVersion, setOpenVersion] = useState<string | undefined>(undefined);
  const template = useResource((signal) => client.get("/api/v1/templates/{templateId}", { path: { templateId: props.id }, signal }), [client, props.id]);
  const versions = useResource((signal) => client.get("/api/v1/templates/{templateId}/versions", { path: { templateId: props.id }, signal }), [client, props.id]);
  if (template.result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (template.result.state === "failed") {
    return <ProblemAlert problem={template.result.problem} onRetry={template.reload} />;
  }
  const row = template.result.value;
  const active = row.status === "active";
  const reloadAll = (): void => {
    template.reload();
    versions.reload();
    props.onChanged();
  };
  const toggle = (): void => {
    void change
      .run(
        () =>
          client.post(`/api/v1/templates/{templateId}/${active ? "deactivate" : "reactivate"}` as "/api/v1/templates/{templateId}/deactivate", {
            path: { templateId: row.id },
            headers: { "If-Match": ifMatch(row) },
          }),
        { success: t(active ? "templates.deactivate" : "templates.reactivate") },
      )
      .then((done) => {
        if (done !== undefined) reloadAll();
      });
  };
  const items = versions.result.state === "done" ? versions.result.value.items : [];
  return (
    <Section
      title={row.name}
      actions={
        <Stack direction="horizontal">
          <Allowed permission="Templates.Templates.Deactivate">
            <Button variant="outline" size="sm" disabled={change.pending} onClick={toggle}>
              {t(active ? "templates.deactivate" : "templates.reactivate")}
            </Button>
          </Allowed>
          <Button variant="outline" size="sm" onClick={props.onClose}>
            {t("templates.close")}
          </Button>
        </Stack>
      }
    >
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
      <dl>
        <div>
          <dt>{t("templates.field.status")}</dt>
          <dd>
            <Badge>{t(`templates.status.${active ? "active" : "inactive"}`)}</Badge>
          </dd>
        </div>
        {row.description === null || row.description === undefined ? null : (
          <div>
            <dt>{t("templates.field.description")}</dt>
            <dd>{row.description}</dd>
          </div>
        )}
        <div>
          <dt>{t("templates.field.hostNames")}</dt>
          <dd>{row.hostNames.join(", ")}</dd>
        </div>
      </dl>
      <Section title={t("templates.versions")}>
        {versions.result.state === "failed" ? <ProblemAlert problem={versions.result.problem} onRetry={versions.reload} /> : null}
        {items.length === 0 && versions.result.state === "done" ? <EmptyState>{t("templates.noVersions")}</EmptyState> : null}
        <ul aria-label={t("templates.versions")}>
          {items.map((version) => {
            const label = version.number === null || version.number === undefined ? t("templates.draft") : t("templates.versionNumber", { number: version.number });
            return (
              <li key={version.id}>
                {t("templates.versionLine", { label, state: knownStates.has(version.state) ? t(`templates.state.${version.state}`) : version.state, errors: version.errorCount })}{" "}
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => {
                    setOpenVersion(openVersion === version.id ? undefined : version.id);
                  }}
                >
                  {t("templates.open")}
                </Button>
              </li>
            );
          })}
        </ul>
        {!active || items.some((version) => version.state === "draft") ? null : (
          <Allowed permission="Templates.Versions.Edit">
            <StartDraft templateId={row.id} versions={items} onDone={reloadAll} onOpen={setOpenVersion} />
          </Allowed>
        )}
      </Section>
      {openVersion === undefined ? null : <VersionDetail key={openVersion} id={openVersion} onChanged={reloadAll} onGone={() => setOpenVersion(undefined)} />}
    </Section>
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
        <Button type="submit" disabled={change.pending}>
          {t("templates.startDraft")}
        </Button>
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
    <Section title={version.number === null || version.number === undefined ? t("templates.draft") : t("templates.versionNumber", { number: version.number })}>
      {dialog}
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
      {draft ? null : <p>{t("templates.version.frozen")}</p>}
      <FormField htmlFor="tpl-version-text" label={t("templates.version.text")}>
        <Textarea
          id="tpl-version-text"
          mono
          readOnly={!draft}
          value={text}
          onChange={(event) => {
            setEdited(event.target.value);
          }}
        />
      </FormField>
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
      <Section title={t("templates.version.errors")}>
        {version.errors.length === 0 ? (
          <p>{t("templates.version.noErrors")}</p>
        ) : (
          <ul aria-label={t("templates.version.errors")}>
            {version.errors.map((error) => (
              <li key={`${error.path}:${error.code}`}>{`${error.path === "" ? "" : `${error.path}: `}${error.message}`}</li>
            ))}
          </ul>
        )}
      </Section>
      {version.components.length === 0 ? null : (
        <Section title={t("templates.version.components")}>
          <ul aria-label={t("templates.version.components")}>
            {version.components.map((component) => (
              <li key={component.name}>{`${component.name} (${component.kind})${component.projectKey === null || component.projectKey === undefined ? "" : ` ${component.projectKey}`}`}</li>
            ))}
          </ul>
        </Section>
      )}
      {version.digest === null || version.digest === undefined ? null : <p>{`${t("templates.version.digest")}: ${version.digest}`}</p>}
    </Section>
  );
}
