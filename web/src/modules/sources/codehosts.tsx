// The Code hosts screen of the Sources module on the kit's list page: the connected code hosts, the dialog that connects one, and the open host as a record section: change it, test the connection, poll now, switch it off or on, its projects (follow or stop following) and the repositories it offers to add as projects.
import { useCallback, useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, RecordLink, RecordSection, declaredColumns, useAsk, useCreateRequest, useDate, useListPage, useT } from "@eolent/shell";
import type { FieldSpec } from "@eolent/shell/forms";
import { FormActions } from "@eolent/shell/forms";
import { useChange, useResource } from "@eolent/shell/data";
import { Badge, Button, Dialog, EmptyState, FormField, Input, Section, Spinner, Stack } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";
import type { operations } from "../../generated/schema.d.ts";
import { lists } from "../../generated/lists.ts";

type HostRow = operations["sourcesSourcesList"]["responses"][200]["content"]["application/json"]["items"][number];

const knownStatuses = new Set(["active", "needsCredential", "deactivated"]);

export function CodeHostsPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const [creating, setCreating] = useState(false);
  useCreateRequest(() => {
    setCreating(true);
  });
  const declared = lists["/api/v1/sources"];
  // The columns keep one identity while what they read stays the same, as useListPage asks.
  const columns = useCallback(
    (open: (id: string) => void) =>
      declaredColumns<HostRow>(declared, [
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
                open(host.id);
              }}
            >
              {host.name}
            </RecordLink>
          ),
        },
        { id: "baseUrl", header: t("sources.codeHosts.field.baseUrl"), cell: (host) => host.baseUrl },
        { id: "status", header: t("sources.codeHosts.field.status"), cell: (host) => <StatusBadge status={host.status} /> },
        { id: "lastPolled", header: t("sources.codeHosts.field.lastPolled"), cell: (host) => (host.lastPolledAt === null || host.lastPolledAt === undefined ? "" : date(host.lastPolledAt)) },
      ]),
    [declared, t, date],
  );
  const createButton = (
    <Allowed permission="Sources.CodeHosts.Create">
      <Button
        onClick={() => {
          setCreating(true);
        }}
      >
        {t("sources.codeHosts.new")}
      </Button>
    </Allowed>
  );
  return useListPage<HostRow, (typeof declared.sortable)[number], (typeof declared.filterable)[number]>({
    title: t("sources.codeHosts.title"),
    sortable: declared.sortable,
    filterable: declared.filterable,
    base: "/code-hosts",
    deps: [client],
    load: (query, signal) => client.get("/api/v1/sources", { query: { limit: 25, ...(query.cursor === undefined ? {} : { cursor: query.cursor }) }, sort: query.sort, signal }),
    columns,
    getRowId: (host) => host.id,
    empty: { none: t("sources.codeHosts.none"), action: createButton },
    actions: createButton,
    detail: (id, close, controls) => <CodeHostDetail key={id} id={id} onChanged={controls.reload} onClose={close} />,
    dialogs: (controls) => (
      <Dialog
        open={creating}
        title={t("sources.codeHosts.new")}
        onClose={() => {
          setCreating(false);
        }}
      >
        <NewCodeHost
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
        <FormActions>
          <Button variant="outline" onClick={props.onClose}>
            {t("sources.codeHosts.close")}
          </Button>
          <Button type="submit" disabled={change.pending || name.trim() === "" || baseUrl.trim() === "" || username.trim() === "" || password === ""}>
            {t("sources.codeHosts.create.submit")}
          </Button>
        </FormActions>
      </Stack>
    </form>
  );
}

/** One code host as a record section: its state, the actions on it, its change form, and its projects with the repositories it offers as a related part. */
function CodeHostDetail(props: { readonly id: string; readonly onChanged: () => void; readonly onClose: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const [message, setMessage] = useState<string | undefined>(undefined);
  // A poll changes the projects: the part is drawn again (a new key) so its lines and the "Added" marks are read afresh.
  const [polls, setPolls] = useState(0);
  const load = useCallback((signal: AbortSignal) => client.get("/api/v1/sources/{sourceId}", { path: { sourceId: props.id }, signal }), [client, props.id]);
  const fields: readonly FieldSpec[] = [
    {
      name: "status",
      label: t("sources.codeHosts.field.status"),
      display: "badge",
      options: [
        { value: "active", label: t("sources.codeHosts.status.active") },
        { value: "needsCredential", label: t("sources.codeHosts.status.needsCredential") },
        { value: "deactivated", label: t("sources.codeHosts.status.deactivated") },
      ],
      tones: { active: "success" },
      readOnly: true,
    },
    { name: "name", label: t("sources.codeHosts.field.name"), required: true, maxLength: 100, formOnly: true },
    { name: "baseUrl", label: t("sources.codeHosts.field.baseUrl"), required: true, maxLength: 500 },
    { name: "username", label: t("sources.codeHosts.field.username"), required: true, maxLength: 200 },
    { name: "password", label: t("sources.codeHosts.field.passwordNew"), secret: true, setField: "hasCredential", maxLength: 4000, help: t("sources.codeHosts.edit.credentialWarning") },
    { name: "lastPolledAt", label: t("sources.codeHosts.field.lastPolled"), display: "datetime", readOnly: true },
    { name: "lastPollError", label: t("sources.codeHosts.field.lastPollError"), readOnly: true },
  ];
  const switchAction = (what: "deactivate" | "reactivate") => ({
    id: what,
    label: t(`sources.codeHosts.${what}`),
    permission: "Sources.CodeHosts.Deactivate",
    shown: (host: { readonly status: string }) => (host.status !== "deactivated") === (what === "deactivate"),
    run: (host: { readonly id: string; readonly version: string }) =>
      client.post(`/api/v1/sources/{sourceId}/${what}` as "/api/v1/sources/{sourceId}/deactivate", { path: { sourceId: host.id }, headers: { "If-Match": ifMatch(host) } }),
    success: t(`sources.codeHosts.${what}`),
  });
  return (
    <>
      {message === undefined ? null : <p role="status">{message}</p>}
      <RecordSection<Awaited<ReturnType<typeof load>>>
        load={load}
        title={(host) => host.name}
        fields={fields}
        stateField="status"
        update={{
          permission: "Sources.CodeHosts.Update",
          valuesOf: (host) => ({ name: host.name, baseUrl: host.baseUrl, username: host.username ?? "", password: "" }),
          // Only what was typed is sent (JSON Merge Patch); an empty password keeps the credential.
          save: (host, changes) => {
            const { password, ...rest } = changes;
            return client.patch("/api/v1/sources/{sourceId}", {
              path: { sourceId: host.id },
              headers: { "If-Match": ifMatch(host) },
              body: { ...rest, ...(password === undefined || password === "" ? {} : { password }) },
            });
          },
        }}
        actions={[
          {
            id: "test",
            label: t("sources.codeHosts.test"),
            permission: "Sources.CodeHosts.TestConnection",
            run: (host) => {
              setMessage(undefined);
              return client.post("/api/v1/sources/{sourceId}/test-connection", { path: { sourceId: host.id } });
            },
            success: null,
            then: (result) => {
              const outcome = result as { success: boolean; serverVersion?: string | null; errorCode?: string | null };
              setMessage(outcome.success ? t("sources.codeHosts.test.ok", { version: outcome.serverVersion ?? "?" }) : t("sources.codeHosts.test.failed", { code: outcome.errorCode ?? "?" }));
            },
          },
          {
            id: "refresh",
            label: t("sources.codeHosts.refresh"),
            permission: "Sources.PullRequests.Refresh",
            shown: (host) => host.status === "active",
            run: (host) => {
              setMessage(undefined);
              return client.post("/api/v1/sources/{sourceId}/refresh", { path: { sourceId: host.id } });
            },
            success: null,
            then: (result) => {
              const done = result as { projectsPolled: number; projectsFailed: number; created: number; updated: number };
              setMessage(t("sources.codeHosts.refresh.done", { polled: done.projectsPolled, failed: done.projectsFailed, created: done.created, updated: done.updated }));
              setPolls((n) => n + 1);
            },
          },
          switchAction("deactivate"),
          switchAction("reactivate"),
        ]}
        related={[
          {
            id: "projects",
            title: t("sources.codeHosts.projects"),
            permission: "Sources.Projects.Read",
            render: (host, changed) => <Projects key={polls} sourceId={host.id} onChanged={changed} />,
          },
        ]}
        onChanged={props.onChanged}
        onClose={props.onClose}
      />
    </>
  );
}

/** The projects of a host, every page of them (the "Added" mark of the discovery list must know them all), and the repositories the host offers. */
function Projects(props: { readonly sourceId: string; readonly onChanged: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const projects = useResource(async (signal) => {
    const all: Awaited<ReturnType<typeof client.get<"/api/v1/projects">>>["items"] = [];
    let cursor: string | undefined;
    do {
      const page = await client.get("/api/v1/projects", { query: { limit: 100, ...(cursor === undefined ? {} : { cursor }) }, filter: { sourceId: props.sourceId }, signal });
      all.push(...page.items);
      cursor = page.nextCursor ?? undefined;
    } while (cursor !== undefined);
    return { items: all };
  }, [client, props.sourceId]);
  const reloadAll = (): void => {
    projects.reload();
    props.onChanged();
  };
  const items = projects.result.state === "done" ? projects.result.value.items : [];
  return (
    <Stack>
      {projects.result.state === "loading" ? <Spinner label={t("shell.loading")} /> : null}
      {projects.result.state === "failed" ? <ProblemAlert problem={projects.result.problem} onRetry={projects.reload} /> : null}
      {items.length === 0 && projects.result.state === "done" ? <EmptyState>{t("sources.codeHosts.projects.none")}</EmptyState> : null}
      <ul aria-label={t("sources.codeHosts.projects")}>
        {items.map((project) => (
          <ProjectLine key={project.id} project={project} onChanged={reloadAll} />
        ))}
      </ul>
      <Allowed permission="Sources.Projects.Discover">
        <Allowed permission="Sources.Projects.Create">
          <Discover sourceId={props.sourceId} known={items.map((project) => `${project.hostKey}/${project.repoKey}`)} onAdded={reloadAll} />
        </Allowed>
      </Allowed>
    </Stack>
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
