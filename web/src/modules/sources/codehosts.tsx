// The Code hosts screen of the Sources module: the connected code hosts, the form that connects one, and the detail of one: change it, test the connection, poll now, switch it off or on, its projects (follow or stop following) and the repositories it offers to add as projects.
import { useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, RecordLink, useAsk, useCreateRequest, useDate, useGridLabels, useSelectedRecord, useT } from "@eolent/shell";
import { useChange, useList, useResource } from "@eolent/shell/data";
import { Badge, Button, DataGrid, Detail, DetailList, EmptyState, FormField, Input, LoadMore, Page, Section, Spinner, Stack, Toolbar } from "@eolent/ui";
import type { GridColumn } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";

const knownStatuses = new Set(["active", "needsCredential", "deactivated"]);

export function CodeHostsPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const labels = useGridLabels();
  const [selected, setSelected] = useSelectedRecord("/code-hosts");
  const [creating, setCreating] = useState(false);
  useCreateRequest(() => {
    setCreating(true);
  });
  const list = useList((cursor, signal) => client.get("/api/v1/sources", { query: { limit: 25, ...(cursor === undefined ? {} : { cursor }) }, signal }), [client]);
  type Row = (typeof list.items)[number];
  const columns: GridColumn<Row>[] = [
    {
      id: "name",
      header: t("sources.codeHosts.field.name"),
      hideable: false,
      cell: (host) => (
        <RecordLink
          base="/code-hosts"
          id={host.id}
          variant="ghost"
          size="sm"
          onSelect={() => {
            setCreating(false);
            setSelected(host.id);
          }}
        >
          {host.name}
        </RecordLink>
      ),
    },
    { id: "baseUrl", header: t("sources.codeHosts.field.baseUrl"), cell: (host) => host.baseUrl },
    { id: "status", header: t("sources.codeHosts.field.status"), cell: (host) => <StatusBadge status={host.status} /> },
    { id: "lastPolled", header: t("sources.codeHosts.field.lastPolled"), cell: (host) => (host.lastPolledAt === null || host.lastPolledAt === undefined ? "" : date(host.lastPolledAt)) },
  ];
  const detail = creating ? (
    <NewCodeHost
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
    <CodeHostDetail
      key={selected}
      id={selected}
      onChanged={list.reload}
      onClose={() => {
        setSelected(undefined);
      }}
    />
  );
  return (
    <Page title={t("sources.codeHosts.title")} detail={detail}>
      <Toolbar>
        <Allowed permission="Sources.CodeHosts.Create">
          <Button
            onClick={() => {
              setSelected(undefined);
              setCreating(true);
            }}
          >
            {t("sources.codeHosts.new")}
          </Button>
        </Allowed>
        <Button variant="outline" onClick={list.reload}>
          {t("sources.codeHosts.reload")}
        </Button>
      </Toolbar>
      {list.problem === undefined ? null : <ProblemAlert problem={list.problem} onRetry={list.reload} />}
      <DataGrid
        columns={columns}
        rows={list.items}
        getRowId={(host) => host.id}
        labels={labels}
        selectedId={selected}
        loading={list.loading}
        empty={list.problem === undefined ? <EmptyState>{t("sources.codeHosts.none")}</EmptyState> : undefined}
      />
      <LoadMore hasMore={list.hasMore} loading={list.loading} onMore={list.more} label={t("sources.codeHosts.more")} loadingLabel={t("shell.loading")} />
    </Page>
  );
}

function StatusBadge(props: { readonly status: string }): ReactNode {
  const t = useT();
  return <Badge>{knownStatuses.has(props.status) ? t(`sources.codeHosts.status.${props.status}`) : props.status}</Badge>;
}

function NewCodeHost(props: { readonly onClose: () => void; readonly onCreated: (id: string) => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [name, setName] = useState("");
  const [baseUrl, setBaseUrl] = useState("");
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const field = (id: string, label: string, value: string, set: (value: string) => void, error: string | undefined, secret = false): ReactNode => (
    <FormField htmlFor={id} label={label} error={error}>
      <Input
        id={id}
        value={value}
        type={secret ? "password" : "text"}
        autoComplete={secret ? "new-password" : "off"}
        required
        onChange={(event) => {
          set(event.target.value);
        }}
      />
    </FormField>
  );
  return (
    <Section
      title={t("sources.codeHosts.new")}
      actions={
        <Button variant="outline" size="sm" onClick={props.onClose}>
          {t("sources.codeHosts.close")}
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
                client.post("/api/v1/sources", {
                  body: { kind: null, name: name.trim(), baseUrl: baseUrl.trim(), authScheme: null, username: username.trim(), password },
                  headers: { "Idempotency-Key": idempotencyKey },
                }),
              { create: true, success: t("sources.codeHosts.create.submit") },
            )
            .then((created) => {
              if (created !== undefined) props.onCreated(created.id);
            });
        }}
      >
        <Stack>
          {field("host-name", t("sources.codeHosts.field.name"), name, setName, change.fields.name)}
          {field("host-url", t("sources.codeHosts.field.baseUrl"), baseUrl, setBaseUrl, change.fields.baseUrl)}
          {field("host-user", t("sources.codeHosts.field.username"), username, setUsername, change.fields.username)}
          {field("host-password", t("sources.codeHosts.field.password"), password, setPassword, change.fields.password, true)}
          {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
          <Button type="submit" disabled={change.pending || name.trim() === "" || baseUrl.trim() === "" || username.trim() === "" || password === ""}>
            {t("sources.codeHosts.create.submit")}
          </Button>
        </Stack>
      </form>
    </Section>
  );
}

/** One code host: its state, the actions on it, its change form, its projects and the repositories it offers. */
function CodeHostDetail(props: { readonly id: string; readonly onChanged: () => void; readonly onClose: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const change = useChange();
  const [message, setMessage] = useState<string | undefined>(undefined);
  const [editing, setEditing] = useState(false);
  const host = useResource((signal) => client.get("/api/v1/sources/{sourceId}", { path: { sourceId: props.id }, signal }), [client, props.id]);
  // Every project of the host, a page at a time: the "Added" mark of the discovery list must know them all.
  const projects = useResource(async (signal) => {
    const all: Awaited<ReturnType<typeof client.get<"/api/v1/projects">>>["items"] = [];
    let cursor: string | undefined;
    do {
      const page = await client.get("/api/v1/projects", { query: { limit: 100, ...(cursor === undefined ? {} : { cursor }) }, filter: { sourceId: props.id }, signal });
      all.push(...page.items);
      cursor = page.nextCursor ?? undefined;
    } while (cursor !== undefined);
    return { items: all };
  }, [client, props.id]);
  if (host.result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (host.result.state === "failed") {
    return <ProblemAlert problem={host.result.problem} onRetry={host.reload} />;
  }
  const row = host.result.value;
  const active = row.status !== "deactivated";
  const reloadAll = (): void => {
    host.reload();
    projects.reload();
    props.onChanged();
  };
  const test = (): void => {
    setMessage(undefined);
    void change.run(() => client.post("/api/v1/sources/{sourceId}/test-connection", { path: { sourceId: row.id } }), {}).then((result) => {
      if (result === undefined) return;
      setMessage(result.success ? t("sources.codeHosts.test.ok", { version: result.serverVersion ?? "?" }) : t("sources.codeHosts.test.failed", { code: result.errorCode ?? "?" }));
    });
  };
  const refresh = (): void => {
    setMessage(undefined);
    void change.run(() => client.post("/api/v1/sources/{sourceId}/refresh", { path: { sourceId: row.id } }), {}).then((result) => {
      if (result === undefined) return;
      setMessage(t("sources.codeHosts.refresh.done", { polled: result.projectsPolled, failed: result.projectsFailed, created: result.created, updated: result.updated }));
      reloadAll();
    });
  };
  const toggle = (): void => {
    void change
      .run(
        () =>
          client.post(`/api/v1/sources/{sourceId}/${active ? "deactivate" : "reactivate"}` as "/api/v1/sources/{sourceId}/deactivate", {
            path: { sourceId: row.id },
            headers: { "If-Match": ifMatch(row) },
          }),
        { success: t(active ? "sources.codeHosts.deactivate" : "sources.codeHosts.reactivate") },
      )
      .then((done) => {
        if (done !== undefined) reloadAll();
      });
  };
  const items = projects.result.state === "done" ? projects.result.value.items : [];
  return (
    <Section
      title={row.name}
      actions={
        <Stack direction="horizontal">
          <Allowed permission="Sources.CodeHosts.TestConnection">
            <Button variant="outline" size="sm" disabled={change.pending} onClick={test}>
              {t("sources.codeHosts.test")}
            </Button>
          </Allowed>
          <Allowed permission="Sources.PullRequests.Refresh">
            <Button variant="outline" size="sm" disabled={change.pending || row.status !== "active"} onClick={refresh}>
              {t("sources.codeHosts.refresh")}
            </Button>
          </Allowed>
          <Allowed permission="Sources.CodeHosts.Deactivate">
            <Button variant="outline" size="sm" disabled={change.pending} onClick={toggle}>
              {t(active ? "sources.codeHosts.deactivate" : "sources.codeHosts.reactivate")}
            </Button>
          </Allowed>
          <Button variant="outline" size="sm" onClick={props.onClose}>
            {t("sources.codeHosts.close")}
          </Button>
        </Stack>
      }
    >
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
      {message === undefined ? null : <p role="status">{message}</p>}
      <DetailList>
        <Detail label={t("sources.codeHosts.field.baseUrl")}>{row.baseUrl}</Detail>
        <Detail label={t("sources.codeHosts.field.username")}>{row.username ?? ""}</Detail>
        <Detail label={t("sources.codeHosts.field.status")}><StatusBadge status={row.status} /></Detail>
        <Detail label={t("sources.codeHosts.field.credential")}>{t(row.hasCredential ? "sources.codeHosts.credential.set" : "sources.codeHosts.credential.missing")}</Detail>
        {row.lastPolledAt === null || row.lastPolledAt === undefined ? null : (
          <Detail label={t("sources.codeHosts.field.lastPolled")}>{date(row.lastPolledAt)}</Detail>
        )}
        {row.lastPollError === null || row.lastPollError === undefined ? null : (
          <Detail label={t("sources.codeHosts.field.lastPollError")}>{row.lastPollError}</Detail>
        )}
      </DetailList>
      <Allowed permission="Sources.CodeHosts.Update">
        {editing ? (
          <EditCodeHost
            host={row}
            onDone={() => {
              setEditing(false);
              reloadAll();
            }}
            onCancel={() => {
              setEditing(false);
            }}
          />
        ) : (
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              setEditing(true);
            }}
          >
            {t("sources.codeHosts.edit")}
          </Button>
        )}
      </Allowed>
      <Section title={t("sources.codeHosts.projects")}>
        {projects.result.state === "failed" ? <ProblemAlert problem={projects.result.problem} onRetry={projects.reload} /> : null}
        {items.length === 0 && projects.result.state === "done" ? <EmptyState>{t("sources.codeHosts.projects.none")}</EmptyState> : null}
        <ul aria-label={t("sources.codeHosts.projects")}>
          {items.map((project) => (
            <ProjectLine key={project.id} project={project} onChanged={reloadAll} />
          ))}
        </ul>
      </Section>
      <Allowed permission="Sources.Projects.Discover">
        <Allowed permission="Sources.Projects.Create">
          <Discover sourceId={row.id} known={items.map((project) => `${project.hostKey}/${project.repoKey}`)} onAdded={reloadAll} />
        </Allowed>
      </Allowed>
    </Section>
  );
}

/** Changes the name, address, user name or password of a code host: only what was typed is sent (JSON Merge Patch). */
function EditCodeHost(props: {
  readonly host: { readonly id: string; readonly version: string; readonly name: string; readonly baseUrl: string; readonly username?: string | null };
  readonly onDone: () => void;
  readonly onCancel: () => void;
}): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [name, setName] = useState(props.host.name);
  const [baseUrl, setBaseUrl] = useState(props.host.baseUrl);
  const [username, setUsername] = useState(props.host.username ?? "");
  const [password, setPassword] = useState("");
  const body = {
    ...(name.trim() !== props.host.name ? { name: name.trim() } : {}),
    ...(baseUrl.trim() !== props.host.baseUrl ? { baseUrl: baseUrl.trim() } : {}),
    ...(username.trim() !== (props.host.username ?? "") ? { username: username.trim() } : {}),
    ...(password === "" ? {} : { password }),
  };
  const clearsCredential = "baseUrl" in body || "username" in body;
  const input = (id: string, label: string, value: string, set: (value: string) => void, error: string | undefined, secret = false): ReactNode => (
    <FormField htmlFor={id} label={label} error={error}>
      <Input
        id={id}
        value={value}
        type={secret ? "password" : "text"}
        autoComplete={secret ? "new-password" : "off"}
        onChange={(event) => {
          set(event.target.value);
        }}
      />
    </FormField>
  );
  return (
    <form
      noValidate
      onSubmit={(event) => {
        event.preventDefault();
        void change
          .run(() => client.patch("/api/v1/sources/{sourceId}", { path: { sourceId: props.host.id }, headers: { "If-Match": ifMatch(props.host) }, body }), { success: t("sources.codeHosts.save") })
          .then((done) => {
            if (done !== undefined) props.onDone();
          });
      }}
    >
      <Stack>
        {input("edit-name", t("sources.codeHosts.field.name"), name, setName, change.fields.name)}
        {input("edit-url", t("sources.codeHosts.field.baseUrl"), baseUrl, setBaseUrl, change.fields.baseUrl)}
        {input("edit-user", t("sources.codeHosts.field.username"), username, setUsername, change.fields.username)}
        {input("edit-password", t("sources.codeHosts.field.passwordNew"), password, setPassword, change.fields.password, true)}
        {clearsCredential && password === "" ? <p role="note">{t("sources.codeHosts.edit.credentialWarning")}</p> : null}
        {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
        <Stack direction="horizontal">
          <Button type="submit" disabled={change.pending || Object.keys(body).length === 0}>
            {t("sources.codeHosts.save")}
          </Button>
          <Button variant="outline" onClick={props.onCancel}>
            {t("sources.codeHosts.close")}
          </Button>
        </Stack>
      </Stack>
    </form>
  );
}

/** A project of the host: Follow or Stop following, Rename, and Deactivate (after asking) or Reactivate. A deactivated project is not polled and cannot be followed (PRD P4). */
function ProjectLine(props: {
  readonly project: { readonly id: string; readonly name: string; readonly isFollowed: boolean; readonly status: string; readonly version: string };
  readonly onChanged: () => void;
}): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [ask, dialog] = useAsk();
  const [renaming, setRenaming] = useState<string | undefined>(undefined);
  const { project } = props;
  const active = project.status !== "deactivated";
  const patch = (body: { name?: string; isFollowed?: boolean }, after?: () => void): void => {
    void change.run(() => client.patch("/api/v1/projects/{projectId}", { path: { projectId: project.id }, headers: { "If-Match": ifMatch(project) }, body }), {}).then((done) => {
      if (done === undefined) return;
      after?.();
      props.onChanged();
    });
  };
  const switchTo = (what: "deactivate" | "reactivate"): void => {
    void change
      .run(() => client.post(`/api/v1/projects/{projectId}/${what}` as "/api/v1/projects/{projectId}/deactivate", { path: { projectId: project.id }, headers: { "If-Match": ifMatch(project) } }), {})
      .then((done) => {
        if (done !== undefined) props.onChanged();
      });
  };
  return (
    <li>
      {dialog}
      {renaming === undefined ? (
        `${project.name} (${active ? t(project.isFollowed ? "sources.codeHosts.projects.followed" : "sources.codeHosts.projects.notFollowed") : t("sources.codeHosts.projects.deactivated")}) `
      ) : (
        <form
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            patch({ name: renaming.trim() }, () => {
              setRenaming(undefined);
            });
          }}
        >
          <Input
            aria-label={t("sources.codeHosts.projects.name")}
            value={renaming}
            maxLength={255}
            onChange={(event) => {
              setRenaming(event.target.value);
            }}
          />
          <Button type="submit" size="sm" disabled={change.pending || renaming.trim() === "" || renaming.trim() === project.name}>
            {t("sources.codeHosts.save")}
          </Button>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setRenaming(undefined);
            }}
          >
            {t("sources.codeHosts.close")}
          </Button>
        </form>
      )}
      {renaming !== undefined ? null : (
        <>
          {active ? (
            <Allowed permission="Sources.Projects.Update">
              <Button
                variant="ghost"
                size="sm"
                disabled={change.pending}
                onClick={() => {
                  patch({ isFollowed: !project.isFollowed });
                }}
              >
                {t(project.isFollowed ? "sources.codeHosts.projects.unfollow" : "sources.codeHosts.projects.follow")}
              </Button>
              <Button
                variant="ghost"
                size="sm"
                disabled={change.pending}
                onClick={() => {
                  setRenaming(project.name);
                }}
              >
                {t("sources.codeHosts.projects.rename")}
              </Button>
            </Allowed>
          ) : null}
          <Allowed permission="Sources.Projects.Deactivate">
            <Button
              variant="ghost"
              size="sm"
              disabled={change.pending}
              onClick={() => {
                if (!active) {
                  switchTo("reactivate");
                  return;
                }
                ask(
                  { title: t("sources.codeHosts.projects.deactivate.title", { name: project.name }), detail: t("sources.codeHosts.projects.deactivate.detail"), confirmLabel: t("sources.codeHosts.projects.deactivate"), cancelLabel: t("sources.codeHosts.close"), destructive: true },
                  () => {
                    switchTo("deactivate");
                  },
                );
              }}
            >
              {t(active ? "sources.codeHosts.projects.deactivate" : "sources.codeHosts.projects.reactivate")}
            </Button>
          </Allowed>
        </>
      )}
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
    </li>
  );
}

type Offered = { readonly hostKey: string; readonly repoKey: string; readonly name: string; readonly defaultBranch?: string | null; readonly cloneUrl?: string | null; readonly webUrl?: string | null };

/** The repositories the host offers, a page at a time, each with Add (a followed project). Nothing is stored until Add. */
function Discover(props: { readonly sourceId: string; readonly known: readonly string[]; readonly onAdded: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [offered, setOffered] = useState<readonly Offered[] | undefined>(undefined);
  const [next, setNext] = useState<number | null>(null);
  const [added, setAdded] = useState<readonly string[]>([]);
  const keyOf = (repository: Offered): string => `${repository.hostKey}/${repository.repoKey}`;
  const load = (start: number): void => {
    void change.run(() => client.get("/api/v1/sources/{sourceId}/repositories", { path: { sourceId: props.sourceId }, query: { start } }), {}).then((page) => {
      if (page === undefined) return;
      setOffered((before) => [...(start === 0 ? [] : (before ?? [])), ...page.items]);
      setNext(page.nextStart ?? null);
    });
  };
  return (
    <Section title={t("sources.codeHosts.discover")}>
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
      {offered === undefined ? (
        <Button
          variant="outline"
          disabled={change.pending}
          onClick={() => {
            load(0);
          }}
        >
          {t("sources.codeHosts.discover.load")}
        </Button>
      ) : offered.length === 0 ? (
        <EmptyState>{t("sources.codeHosts.discover.none")}</EmptyState>
      ) : (
        <ul aria-label={t("sources.codeHosts.discover")}>
          {offered.map((repository) => {
            const done = props.known.includes(keyOf(repository)) || added.includes(keyOf(repository));
            return (
              <li key={keyOf(repository)}>
                {`${repository.hostKey}/${repository.name} `}
                {done ? (
                  <Badge>{t("sources.codeHosts.discover.added")}</Badge>
                ) : repository.cloneUrl === null || repository.cloneUrl === undefined ? (
                  <Badge>{t("sources.codeHosts.discover.noClone")}</Badge>
                ) : (
                  <Button
                    variant="ghost"
                    size="sm"
                    disabled={change.pending}
                    onClick={() => {
                      const cloneUrl = repository.cloneUrl ?? "";
                      void change
                        .run(
                          (idempotencyKey) =>
                            client.post("/api/v1/projects", {
                              body: {
                                sourceId: props.sourceId,
                                hostKey: repository.hostKey,
                                repoKey: repository.repoKey,
                                name: repository.name,
                                cloneUrl,
                                webUrl: repository.webUrl ?? null,
                                defaultBranch: repository.defaultBranch ?? null,
                                isFollowed: true,
                              },
                              headers: { "Idempotency-Key": idempotencyKey },
                            }),
                          { create: true },
                        )
                        .then((created) => {
                          if (created === undefined) return;
                          setAdded((before) => [...before, keyOf(repository)]);
                          props.onAdded();
                        });
                    }}
                  >
                    {t("sources.codeHosts.discover.add")}
                  </Button>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {next === null ? null : (
        <Button
          variant="outline"
          disabled={change.pending}
          onClick={() => {
            load(next);
          }}
        >
          {t("sources.codeHosts.discover.more")}
        </Button>
      )}
    </Section>
  );
}
