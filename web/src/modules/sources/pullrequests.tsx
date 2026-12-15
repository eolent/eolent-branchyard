// The Pull requests screen of the Sources module: the open pull requests of the followed projects (read only), with a state, a project and a text filter, the detail of one, and a refresh of a project.
import { useState } from "react";
import type { ReactNode } from "react";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, RecordLink, useDate, useGridLabels, useSelectedRecord, useT } from "@eolent/shell";
import { useChange, useList, useResource } from "@eolent/shell/data";
import { Badge, Button, DataGrid, Detail, DetailList, EmptyState, FormField, Input, LoadMore, Page, Section, Select, Spinner, Stack, Toolbar } from "@eolent/ui";
import type { GridColumn } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";

const states = ["open", "merged", "declined", "gone"] as const;
type StateChoice = (typeof states)[number] | "all";

/** What `filter[state]` carries: one state, or all of them (an empty list would mean every state too, but naming them is plainer). */
const stateFilter = (choice: StateChoice): string => (choice === "all" ? states.join(",") : choice);

const isStateChoice = (value: string): value is StateChoice => value === "all" || (states as readonly string[]).includes(value);

/** The pull requests of the followed projects: a list, and the detail of the selected one (`/pull-requests/<id>`). */
export function PullRequestsPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const labels = useGridLabels();
  const [selected, setSelected] = useSelectedRecord("/pull-requests");
  const [state, setState] = useState<StateChoice>("open");
  const [projectId, setProjectId] = useState("");
  const [typed, setTyped] = useState("");
  const [q, setQ] = useState("");
  const projects = useResource((signal) => client.get("/api/v1/projects", { query: { limit: 100 }, filter: { isFollowed: "true" }, signal }), [client]);
  const projectItems = projects.result.state === "done" ? projects.result.value.items : [];
  const nameOf = (id: string): string => projectItems.find((project) => project.id === id)?.name ?? id;
  const list = useList(
    (cursor, signal) =>
      client.get("/api/v1/pull-requests", {
        query: { limit: 25, ...(cursor === undefined ? {} : { cursor }), ...(q === "" ? {} : { q }) },
        filter: { state: stateFilter(state), ...(projectId === "" ? {} : { projectId }) },
        signal,
      }),
    [client, state, projectId, q],
  );
  type Row = (typeof list.items)[number];
  const columns: GridColumn<Row>[] = [
    {
      id: "number",
      header: t("sources.pullRequests.field.number"),
      hideable: false,
      cell: (pullRequest) => (
        <RecordLink
          base="/pull-requests"
          id={pullRequest.id}
          variant="ghost"
          size="sm"
          onSelect={() => {
            setSelected(pullRequest.id);
          }}
        >
          {`#${String(pullRequest.number)}`}
        </RecordLink>
      ),
    },
    { id: "title", header: t("sources.pullRequests.field.title"), cell: (pullRequest) => pullRequest.title },
    { id: "project", header: t("sources.pullRequests.field.project"), cell: (pullRequest) => nameOf(pullRequest.projectId) },
    { id: "branches", header: t("sources.pullRequests.field.branches"), cell: (pullRequest) => `${pullRequest.sourceBranch} → ${pullRequest.targetBranch}` },
    { id: "author", header: t("sources.pullRequests.field.author"), cell: (pullRequest) => pullRequest.authorName ?? "" },
    {
      id: "state",
      header: t("sources.pullRequests.field.state"),
      cell: (pullRequest) => (
        <Stack direction="horizontal">
          <Badge>{stateLabel(t, pullRequest.state)}</Badge>
          {pullRequest.isFromFork ? <Badge>{t("sources.pullRequests.field.fork")}</Badge> : null}
        </Stack>
      ),
    },
    { id: "updated", header: t("sources.pullRequests.field.updated"), cell: (pullRequest) => date(pullRequest.updatedAtHost) },
  ];
  return (
    <Page
      title={t("sources.pullRequests.title")}
      detail={
        selected === undefined ? null : (
          <PullRequestDetail
            key={selected}
            id={selected}
            projectName={nameOf}
            onClose={() => {
              setSelected(undefined);
            }}
          />
        )
      }
    >
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          setQ(typed.trim());
        }}
      >
        <Toolbar>
          <FormField htmlFor="pr-state" label={t("sources.pullRequests.state")}>
            <Select
              id="pr-state"
              value={state}
              onChange={(event) => {
                const value = event.target.value;
                if (isStateChoice(value)) setState(value);
              }}
            >
              {[...states, "all" as const].map((choice) => (
                <option key={choice} value={choice}>
                  {t(`sources.pullRequests.state.${choice}`)}
                </option>
              ))}
            </Select>
          </FormField>
          <FormField htmlFor="pr-project" label={t("sources.pullRequests.project")}>
            <Select
              id="pr-project"
              value={projectId}
              onChange={(event) => {
                setProjectId(event.target.value);
              }}
            >
              <option value="">{t("sources.pullRequests.allProjects")}</option>
              {projectItems.map((project) => (
                <option key={project.id} value={project.id}>
                  {project.name}
                </option>
              ))}
            </Select>
          </FormField>
          <FormField htmlFor="pr-q" label={t("sources.pullRequests.search")} help={t("sources.pullRequests.searchHelp")}>
            <Input
              id="pr-q"
              type="search"
              value={typed}
              onChange={(event) => {
                setTyped(event.target.value);
              }}
            />
          </FormField>
          <Button type="submit" variant="outline">
            {t("sources.pullRequests.search")}
          </Button>
          {projectId === "" ? null : <RefreshProject key={projectId} projectId={projectId} onDone={list.reload} />}
        </Toolbar>
      </form>
      {list.problem === undefined ? null : <ProblemAlert problem={list.problem} onRetry={list.reload} />}
      <DataGrid
        columns={columns}
        rows={list.items}
        getRowId={(pullRequest) => pullRequest.id}
        labels={labels}
        selectedId={selected}
        loading={list.loading}
        empty={list.problem === undefined ? <EmptyState>{t("sources.pullRequests.none")}</EmptyState> : undefined}
      />
      <LoadMore hasMore={list.hasMore} loading={list.loading} onMore={list.more} label={t("sources.pullRequests.more")} loadingLabel={t("shell.loading")} />
    </Page>
  );
}

function stateLabel(t: (key: string) => string, state: string): string {
  return isStateChoice(state) ? t(`sources.pullRequests.state.${state}`) : state;
}

/** The button that polls one project now; a refusal (429 when the host was polled a moment ago) shows the platform's own message. */
function RefreshProject(props: { readonly projectId: string; readonly onDone: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [outcome, setOutcome] = useState("");
  return (
    <Allowed permission="Sources.PullRequests.Refresh">
      <Stack>
        <Button
          variant="outline"
          disabled={change.pending}
          onClick={() => {
            setOutcome("");
            void change
              .run(() => client.post("/api/v1/projects/{projectId}/refresh", { path: { projectId: props.projectId } }), { success: null })
              .then((result) => {
                if (result === undefined) return;
                setOutcome(
                  result.failure !== null
                    ? t("sources.pullRequests.refreshFailed", { failure: result.failure })
                    : result.projectsFailed > 0
                      ? t("sources.pullRequests.refreshPartial", { failed: result.projectsFailed, polled: result.projectsPolled })
                      : t("sources.pullRequests.refreshed", { created: result.created, updated: result.updated, closed: result.closed }),
                );
                props.onDone();
              });
          }}
        >
          {t(change.pending ? "sources.pullRequests.refreshing" : "sources.pullRequests.refresh")}
        </Button>
        {outcome === "" ? null : <span role="status">{outcome}</span>}
        {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
      </Stack>
    </Allowed>
  );
}

function PullRequestDetail(props: { readonly id: string; readonly projectName: (id: string) => string; readonly onClose: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const { result, reload } = useResource((signal) => client.get("/api/v1/pull-requests/{pullRequestId}", { path: { pullRequestId: props.id }, signal }), [client, props.id]);
  if (result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (result.state === "failed") {
    return <ProblemAlert problem={result.problem} onRetry={reload} />;
  }
  const pr = result.value;
  const rows: readonly (readonly [string, string])[] = [
    [t("sources.pullRequests.field.project"), props.projectName(pr.projectId)],
    [t("sources.pullRequests.field.state"), stateLabel(t, pr.state)],
    [t("sources.pullRequests.field.branches"), `${pr.sourceBranch} → ${pr.targetBranch}`],
    [t("sources.pullRequests.field.author"), pr.authorName ?? ""],
    [t("sources.pullRequests.field.fork"), t(pr.isFromFork ? "sources.pullRequests.yes" : "sources.pullRequests.no")],
    [t("sources.pullRequests.field.head"), pr.headCommit],
    [t("sources.pullRequests.field.opened"), date(pr.openedAt)],
    [t("sources.pullRequests.field.updated"), date(pr.updatedAtHost)],
    [t("sources.pullRequests.field.closed"), date(pr.closedAt)],
  ];
  return (
    <Section
      title={`#${String(pr.number)} ${pr.title}`}
      actions={
        <Button variant="outline" size="sm" onClick={props.onClose}>
          {t("sources.pullRequests.close")}
        </Button>
      }
    >
      <DetailList>
        {rows.map(([label, value]) => (
          <Detail key={label} label={label}>
            {value}
          </Detail>
        ))}
      </DetailList>
      {pr.webUrl === null || !/^https?:\/\//i.test(pr.webUrl) ? null : (
        <a href={pr.webUrl} target="_blank" rel="noopener noreferrer">
          {t("sources.pullRequests.openAtHost")}
        </a>
      )}
    </Section>
  );
}
