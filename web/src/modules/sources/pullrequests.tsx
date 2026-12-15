// The Pull requests screen of the Sources module: the open pull requests of the followed projects (read only), with a state, a project and a text filter, the detail of one, and a refresh of a project.
import { useCallback, useMemo, useRef, useState } from "react";
import type { RefObject } from "react";
import type { ReactNode } from "react";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, RecordLink, RecordSection, declaredColumns, useDate, useGridQuery, useListPage, useT } from "@eolent/shell";
import type { FieldSpec } from "@eolent/shell/forms";
import { useChange, useResource } from "@eolent/shell/data";
import { Badge, Button, Stack } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";
import type { operations } from "../../generated/schema.d.ts";
import { lists } from "../../generated/lists.ts";

const states = ["open", "merged", "declined", "gone"] as const;
type PullRequestState = (typeof states)[number];

const isState = (value: string): value is PullRequestState => (states as readonly string[]).includes(value);

type PullRequestRow = operations["sourcesPullRequestsList"]["responses"][200]["content"]["application/json"]["items"][number];

/** What the list declares it can be sorted and filtered by; the choice is kept in the address (`?sort=-updatedAtHost&filter[state]=open`), and so is the open record (`/pull-requests/<id>`). */
const declared = lists["/api/v1/pull-requests"];

/** The pull requests of the followed projects: a list, and the detail of the selected one (`/pull-requests/<id>`). */
export function PullRequestsPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  // A refresh of a project reads the list again: the counter is a dependency of the list.
  const [refreshed, setRefreshed] = useState(0);
  const projects = useResource((signal) => client.get("/api/v1/projects", { query: { limit: 100 }, filter: { isFollowed: "true" }, signal }), [client]);
  const projectItems = useMemo(() => (projects.result.state === "done" ? projects.result.value.items : []), [projects.result]);
  const nameOf = useCallback((id: string): string => projectItems.find((project) => project.id === id)?.name ?? id, [projectItems]);
  // The columns keep one identity while what they read stays the same, as useListPage asks.
  const columns = useCallback(
    (open: (id: string) => void) =>
      declaredColumns<PullRequestRow>(declared, [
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
                open(pullRequest.id);
              }}
            >
              {`#${String(pullRequest.number)}`}
            </RecordLink>
          ),
        },
        { id: "title", header: t("sources.pullRequests.field.title"), cell: (pullRequest) => pullRequest.title },
        {
          id: "projectId",
          header: t("sources.pullRequests.field.project"),
          filter: { kind: "select", options: projectItems.map((project) => ({ value: project.id, label: project.name })) },
          cell: (pullRequest) => nameOf(pullRequest.projectId),
        },
        { id: "branches", header: t("sources.pullRequests.field.branches"), cell: (pullRequest) => `${pullRequest.sourceBranch} → ${pullRequest.targetBranch}` },
        { id: "author", header: t("sources.pullRequests.field.author"), cell: (pullRequest) => pullRequest.authorName ?? "" },
        {
          id: "state",
          header: t("sources.pullRequests.field.state"),
          filter: { kind: "select", options: states.map((state) => ({ value: state, label: t(`sources.pullRequests.state.${state}`) })) },
          cell: (pullRequest) => (
            <Stack direction="horizontal">
              <Badge>{stateLabel(t, pullRequest.state)}</Badge>
              {pullRequest.isFromFork ? <Badge>{t("sources.pullRequests.field.fork")}</Badge> : null}
            </Stack>
          ),
        },
        { id: "updatedAtHost", header: t("sources.pullRequests.field.updated"), cell: (pullRequest) => date(pullRequest.updatedAtHost) },
      ]),
    [t, date, projectItems, nameOf],
  );
  // The toolbar is made before the page knows its filters: it reads them from here when it is drawn, after the page was made.
  const gridRef = useRef<GridState | undefined>(undefined);
  const page = useListPage<PullRequestRow, (typeof declared.sortable)[number], (typeof declared.filterable)[number]>({
    title: t("sources.pullRequests.title"),
    sortable: declared.sortable,
    filterable: declared.filterable,
    defaultSort: ["-updatedAtHost"],
    searchable: true,
    searchLabel: t("sources.pullRequests.search"),
    base: "/pull-requests",
    deps: [client, refreshed],
    load: (query, signal) =>
      client.get("/api/v1/pull-requests", {
        query: { limit: 25, ...(query.cursor === undefined ? {} : { cursor: query.cursor }), ...(query.q === undefined ? {} : { q: query.q }) },
        sort: query.sort,
        // No state chosen shows every state, as "Any" says; the host's own default would hide the closed ones.
        filter: { ...query.filter, state: query.filter.state ?? states.join(",") },
        signal,
      }),
    columns,
    getRowId: (pullRequest) => pullRequest.id,
    empty: { none: t("sources.pullRequests.none") },
    toolbar: (
      <RefreshForChosenProject
        gridRef={gridRef}
        onDone={() => {
          setRefreshed((count) => count + 1);
        }}
      />
    ),
    detail: (id, close) => <PullRequestDetail key={id} id={id} projectName={nameOf} onClose={close} />,
  });
  gridRef.current = page.grid;
  return page.element;
}

function stateLabel(t: (key: string) => string, state: string): string {
  return isState(state) ? t(`sources.pullRequests.state.${state}`) : state;
}

type GridState = ReturnType<typeof useGridQuery<(typeof declared.sortable)[number], (typeof declared.filterable)[number]>>;

/** The refresh of the project that the list is filtered to: nothing before a project is chosen. */
function RefreshForChosenProject(props: { readonly gridRef: RefObject<GridState | undefined>; readonly onDone: () => void }): ReactNode {
  const projectId = props.gridRef.current?.filters.projectId;
  return projectId === undefined || projectId === "" ? null : <RefreshProject key={projectId} projectId={projectId} onDone={props.onDone} />;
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

/** The pull request as the record shows it: every field already as the text of the read view (the project by its name, the branches as one line, the dates in the reader's language). */
interface PullRequestView {
  readonly number: number;
  readonly title: string;
  readonly project: string;
  readonly state: string;
  readonly branches: string;
  readonly author: string;
  readonly fork: string;
  readonly head: string;
  readonly opened: string;
  readonly updated: string;
  readonly closed: string;
  readonly webUrl: string | null;
}

function PullRequestDetail(props: { readonly id: string; readonly projectName: (id: string) => string; readonly onClose: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const fields: readonly FieldSpec[] = [
    { name: "project", label: t("sources.pullRequests.field.project"), readOnly: true },
    {
      name: "state",
      label: t("sources.pullRequests.field.state"),
      type: "select",
      options: states.map((state) => ({ value: state, label: t(`sources.pullRequests.state.${state}`) })),
      readOnly: true,
    },
    { name: "branches", label: t("sources.pullRequests.field.branches"), readOnly: true },
    { name: "author", label: t("sources.pullRequests.field.author"), readOnly: true },
    { name: "fork", label: t("sources.pullRequests.field.fork"), readOnly: true },
    { name: "head", label: t("sources.pullRequests.field.head"), readOnly: true },
    { name: "opened", label: t("sources.pullRequests.field.opened"), readOnly: true },
    { name: "updated", label: t("sources.pullRequests.field.updated"), readOnly: true },
    { name: "closed", label: t("sources.pullRequests.field.closed"), readOnly: true },
  ];
  return (
    <RecordSection<PullRequestView>
      load={async (signal) => {
        const pr = await client.get("/api/v1/pull-requests/{pullRequestId}", { path: { pullRequestId: props.id }, signal });
        return {
          number: pr.number,
          title: pr.title,
          project: props.projectName(pr.projectId),
          state: pr.state,
          branches: `${pr.sourceBranch} → ${pr.targetBranch}`,
          author: pr.authorName ?? "",
          fork: t(pr.isFromFork ? "sources.pullRequests.yes" : "sources.pullRequests.no"),
          head: pr.headCommit,
          opened: date(pr.openedAt),
          updated: date(pr.updatedAtHost),
          closed: date(pr.closedAt),
          webUrl: pr.webUrl ?? null,
        };
      }}
      title={(pr) => `#${String(pr.number)} ${pr.title}`}
      fields={fields}
      stateField="state"
      related={[
        {
          id: "host",
          permission: "Sources.PullRequests.Read",
          render: (pr) =>
            pr.webUrl === null || !/^https?:\/\//i.test(pr.webUrl) ? null : (
              <a href={pr.webUrl} target="_blank" rel="noopener noreferrer">
                {t("sources.pullRequests.openAtHost")}
              </a>
            ),
        },
      ]}
      onClose={props.onClose}
    />
  );
}
