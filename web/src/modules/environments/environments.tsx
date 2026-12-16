// The Environments screen: the list of environments (a list page of the kit), the form that deploys a new one from a published template version (a branch or an open pull request per built component),
// and the open environment as a record section with its state, last deployment, error text of a failure, Destroy, links, log, preview, redeploy, stop, start, extend and keep running. The report on the engine is its own page.
import { useCallback, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import type { RecordAction, RelatedPart } from "@eolent/shell";
import { ProblemAlert, RecordLink, RecordSection, declaredColumns, useCreateRequest, useDate, useListPage, useT } from "@eolent/shell";
import type { FieldSpec } from "@eolent/shell/forms";
import { useChange, useResource } from "@eolent/shell/data";
import { Badge, Button, Detail, DetailList, Dialog, EmptyState, FormField, Input, Link, Page, Section, Select, Spinner, Stack, Text, Toolbar } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";
import type { operations } from "../../generated/schema.d.ts";
import { lists } from "../../generated/lists.ts";
import { NewEnvironment, RefsForm } from "./environments-forms.tsx";
import type { PreviewComponents } from "./environments-forms.tsx";
import { EngineCleaning, EngineReportLists, ErrorText, LogPanel, PreviewPanel, RefsList } from "./environments-panels.tsx";

type Row = operations["environmentsEnvironmentsList"]["responses"][200]["content"]["application/json"]["items"][number];
type Environment = operations["environmentsEnvironmentsGet"]["responses"][200]["content"]["application/json"];
/** The environment as the screen shows it: what the API sent and the texts that are made of several of its properties. */
type EnvironmentRecord = Environment & {
  readonly templateLabel: string;
  readonly expiresLabel: string;
  readonly queueLabel: string;
  readonly followLabel: string;
};

/** The states the API uses; an unknown one is shown as it is. */
const knownStates = ["unknown", "creating", "running", "degraded", "stopped", "failed", "destroyed", "queued", "building", "succeeded", "cancelled"] as const;
const knownStateSet: ReadonlySet<string> = new Set(knownStates);

function stateLabel(t: (key: string) => string, state: string): string {
  return knownStateSet.has(state) ? t(`environments.state.${state}`) : state;
}

/**
 * Whether the environment is on its way to a state (a deployment in progress, a stop, a start or a destroy that has not finished): it is then read again on a timer.
 * A stop or a destroy that the engine reports as failed is not on its way anywhere: it stays as it is until someone acts, so it is not read every three seconds for ever.
 */
function isMoving(environment: Environment): boolean {
  const last = environment.lastDeployment;
  return (
    environment.observedState === "creating" ||
    (last !== undefined && last !== null && (last.state === "queued" || last.state === "building")) ||
    (environment.wantedState === "stopped" && environment.observedState !== "stopped" && environment.observedState !== "failed") ||
    (environment.wantedState === "destroyed" && environment.observedState !== "destroyed" && environment.observedState !== "failed")
  );
}

/** Whether the environment is kept running without an expiry (PRD E9). */
function isKept(environment: Environment): boolean {
  return environment.keptAt !== null && environment.keptAt !== undefined;
}

/** What "Stops on" shows: the expiry with the workdays left of a running environment, or since when and why it has none. */
function expiresLabel(environment: Environment, t: ReturnType<typeof useT>, date: ReturnType<typeof useDate>): string {
  if (environment.wantedState !== "destroyed" && isKept(environment)) {
    return t("environments.noExpiry", { date: date(environment.keptAt), reason: environment.keptReason ?? "" });
  }
  return environment.wantedState === "running" ? `${date(environment.expiresAt)} (${t("environments.workdaysLeft", { count: environment.workdaysLeft ?? 0 })})` : "";
}

/** The environments: a list, the New environment form, and the open environment (`/environments/<id>`). */
export function EnvironmentsPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const [creating, setCreating] = useState(false);
  useCreateRequest(() => {
    setCreating(true);
  });
  const declared = lists["/api/v1/environments"];
  const columns = useCallback(
    (open: (id: string) => void) =>
      declaredColumns<Row>(declared, [
        {
          id: "name",
          header: t("environments.field.name"),
          hideable: false,
          cell: (environment) => (
            <RecordLink
              base="/environments"
              id={environment.id}
              variant="ghost"
              size="sm"
              onSelect={() => {
                open(environment.id);
              }}
            >
              {environment.name}
            </RecordLink>
          ),
        },
        { id: "hostName", header: t("environments.field.hostName"), cell: (environment) => environment.hostName },
        { id: "template", header: t("environments.field.template"), cell: (environment) => `${environment.templateName} v${String(environment.templateVersionNumber)}` },
        { id: "state", header: t("environments.field.state"), cell: (environment) => <Badge>{stateLabel(t, environment.observedState)}</Badge> },
        {
          id: "expires",
          header: t("environments.field.expires"),
          // A kept environment says so in one word (since when and why are in the record); a running one shows the day and the workdays left.
          cell: (environment) =>
            environment.wantedState === "destroyed" ? "" : isKept(environment) ? t("environments.keptShort") : environment.wantedState === "running" && environment.expiresAt !== null ? `${date(environment.expiresAt)} (${t("environments.workdaysLeft", { count: environment.workdaysLeft ?? 0 })})` : "",
        },
        { id: "createdAt", header: t("environments.field.created"), cell: (environment) => date(environment.createdAt) },
      ]),
    [declared, t, date],
  );
  // The page actions are given before the page exists, so Reload reads the page's own reload through a ref.
  const reloadRef = useRef<() => void>(() => undefined);
  const newButton = (
    <Allowed permission="Environments.Environments.Create">
      <Button
        onClick={() => {
          setCreating(true);
        }}
      >
        {t("environments.new")}
      </Button>
    </Allowed>
  );
  const page = useListPage<Row, (typeof declared.sortable)[number], (typeof declared.filterable)[number]>({
    title: t("environments.title"),
    sortable: declared.sortable,
    filterable: declared.filterable,
    base: "/environments",
    deps: [client],
    load: (query, signal) =>
      client.get("/api/v1/environments", {
        query: { limit: 25, ...(query.cursor === undefined ? {} : { cursor: query.cursor }) },
        sort: query.sort,
        signal,
      }),
    columns,
    getRowId: (environment) => environment.id,
    empty: { none: t("environments.none"), action: newButton },
    // Reload sits beside New environment: the list is not read on a timer, so a state that changed meanwhile is brought in by hand.
    actions: (
      <Stack direction="horizontal" align="center" gap="sm">
        <Button
          variant="outline"
          onClick={() => {
            reloadRef.current();
          }}
        >
          {t("environments.reload")}
        </Button>
        {newButton}
      </Stack>
    ),
    detail: (id, close, controls) => <EnvironmentDetail id={id} onChanged={controls.reload} onClose={close} />,
    dialogs: (controls) =>
      creating ? (
        <Dialog
          open
          title={t("environments.new")}
          onClose={() => {
            setCreating(false);
          }}
        >
          <NewEnvironment
            onCreated={(id) => {
              setCreating(false);
              controls.setSelected(id);
              controls.reload();
            }}
          />
        </Dialog>
      ) : null,
  });
  reloadRef.current = page.reload;
  return page.element;
}

/** The fields of the read view: the state is the badge beside the name. */
function useEnvironmentFields(): readonly FieldSpec[] {
  const t = useT();
  return useMemo(
    () => [
      {
        name: "observedState",
        label: t("environments.field.state"),
        readOnly: true,
        display: "badge",
        options: knownStates.map((state) => ({ value: state, label: t(`environments.state.${state}`) })),
        tones: { running: "success", failed: "destructive", degraded: "destructive" },
      },
      { name: "hostName", label: t("environments.field.hostName"), readOnly: true },
      { name: "templateLabel", label: t("environments.field.template"), readOnly: true },
      { name: "expiresLabel", label: t("environments.field.expires"), readOnly: true },
      { name: "destroyAt", label: t("environments.field.destroyAt"), readOnly: true, display: "date" },
      { name: "queueLabel", label: t("environments.field.queue"), readOnly: true },
      { name: "observedAt", label: t("environments.field.observedAt"), readOnly: true, display: "date" },
      { name: "observationNote", label: t("environments.field.note"), readOnly: true },
      { name: "followLabel", label: t("environments.field.followNotice"), readOnly: true, wide: true },
      { name: "createdAt", label: t("environments.field.created"), readOnly: true, display: "date" },
      { name: "destroyedAt", label: t("environments.field.destroyed"), readOnly: true, display: "date" },
    ],
    [t],
  );
}

/** One environment: its state, links, last deployment with the error text of a failure, and its actions. */
function EnvironmentDetail(props: { readonly id: string; readonly onChanged: () => void; readonly onClose: () => void }): ReactNode {
  const [generation, setGeneration] = useState(0);
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const fields = useEnvironmentFields();
  const load = (signal: AbortSignal): Promise<EnvironmentRecord> =>
    client.get("/api/v1/environments/{environmentId}", { path: { environmentId: props.id }, signal }).then((environment) => ({
      ...environment,
      templateLabel: `${environment.templateName} v${String(environment.templateVersionNumber)}`,
      expiresLabel: expiresLabel(environment, t, date),
      queueLabel: environment.queuePosition === null || environment.queuePosition === undefined ? "" : t("environments.queuePosition", { position: environment.queuePosition }),
      followLabel: environment.followNotice === null || environment.followNotice === undefined ? "" : t("environments.followNotice", { notice: environment.followNotice }),
    }));
  // Stop and Start are two operations with their own types, so each call is checked against its operation.
  const lifecycle = (
    id: "stop" | "start",
    success: string,
    run: (environment: EnvironmentRecord) => Promise<unknown>,
  ): RecordAction<EnvironmentRecord> => ({
    id,
    label: t(`environments.${id}`),
    permission: "Environments.Environments.ChangeOwn",
    shown: (environment) => environment.wantedState === (id === "stop" ? "running" : "stopped"),
    success,
    run,
  });
  const actions: readonly RecordAction<EnvironmentRecord>[] = [
    lifecycle("stop", t("environments.stopRequested"), (environment) =>
      client.post("/api/v1/environments/{environmentId}/stop", { path: { environmentId: environment.id }, headers: { "If-Match": ifMatch(environment) } }),
    ),
    lifecycle("start", t("environments.startRequested"), (environment) =>
      client.post("/api/v1/environments/{environmentId}/start", { path: { environmentId: environment.id }, headers: { "If-Match": ifMatch(environment) }, body: { components: null } }),
    ),
  ];
  // Destroy is the record's destructive action (the kit asks with the destructive look). The environment stays open, so its state shows while it goes: the section is mounted again, which reads it.
  const destroy: RecordAction<EnvironmentRecord> = {
    id: "destroy",
    label: t("environments.destroy"),
    permission: "Environments.Environments.ChangeOwn",
    shown: (environment) => environment.wantedState !== "destroyed",
    success: t("environments.destroyRequested"),
    ask: (environment) => ({ title: t("environments.destroy.title", { name: environment.name }), detail: t("environments.destroy.detail"), confirmLabel: t("environments.destroy") }),
    run: (environment) =>
      client.post("/api/v1/environments/{environmentId}/destroy", {
        path: { environmentId: environment.id },
        headers: { "If-Match": ifMatch(environment) },
      }),
  };
  const related: readonly RelatedPart<EnvironmentRecord>[] = [
    { id: "extend", permission: "Environments.Environments.ChangeOwn", render: (environment, changed) => (environment.wantedState === "running" && !isKept(environment) ? <ExtendPart environment={environment} onChanged={changed} /> : null) },
    { id: "keep", permission: "Environments.Environments.Keep", render: (environment, changed) => (environment.wantedState === "destroyed" ? null : <KeepPart environment={environment} onChanged={changed} />) },
    { id: "refs", permission: "Environments.Environments.ChangeOwn", render: (environment, changed) => <RefsPart environment={environment} onChanged={changed} /> },
    { id: "preview", permission: "Environments.Preview.Read", render: (environment) => (environment.wantedState === "destroyed" ? null : <PreviewPart environment={environment} />) },
    { id: "links", permission: "Environments.Environments.Read", render: (environment) => <LinksPart environment={environment} /> },
    { id: "lastDeployment", permission: "Environments.Environments.Read", render: (environment) => <LastDeployment environment={environment} /> },
  ];
  return (
    <RecordSection<EnvironmentRecord>
      key={generation}
      load={load}
      title={(environment) => environment.name}
      fields={fields}
      stateField="observedState"
      actions={actions}
      remove={destroy}
      onRemoved={() => {
        setGeneration((count) => count + 1);
        props.onChanged();
      }}
      related={related}
      moving={isMoving}
      onChanged={props.onChanged}
      onClose={props.onClose}
    />
  );
}

/** Extend the environment by 1, 2, 3 or 5 workdays. */
function ExtendPart(props: { readonly environment: EnvironmentRecord; readonly onChanged: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [extendBy, setExtendBy] = useState(3);
  return (
    <Stack>
      <Stack direction="horizontal">
        <Select
          maxWidth="sm"
          aria-label={t("environments.extendBy")}
          value={String(extendBy)}
          onChange={(event) => {
            setExtendBy(Number(event.target.value));
          }}
        >
          {[1, 2, 3, 5].map((days) => (
            <option key={days} value={String(days)}>
              {t("environments.workdays", { count: days })}
            </option>
          ))}
        </Select>
        <Button
          variant="outline"
          size="sm"
          disabled={change.pending}
          onClick={() => {
            void change
              .run(
                () =>
                  client.post("/api/v1/environments/{environmentId}/extend", {
                    path: { environmentId: props.environment.id },
                    headers: { "If-Match": ifMatch(props.environment) },
                    body: { workdays: extendBy },
                  }),
                { success: t("environments.extended") },
              )
              .then((done) => {
                if (done !== undefined) props.onChanged();
              });
          }}
        >
          {t("environments.extend")}
        </Button>
      </Stack>
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
    </Stack>
  );
}

/** Keep the environment running without an expiry, with a reason, or let a kept one expire again (PRD E9). */
function KeepPart(props: { readonly environment: EnvironmentRecord; readonly onChanged: () => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [reason, setReason] = useState("");
  const request = { path: { environmentId: props.environment.id }, headers: { "If-Match": ifMatch(props.environment) } };
  const done = (result: unknown): void => {
    if (result !== undefined) props.onChanged();
  };
  return (
    <Stack>
      {isKept(props.environment) ? (
        <Stack direction="horizontal">
          <Button
            variant="outline"
            size="sm"
            disabled={change.pending}
            onClick={() => {
              void change.run(() => client.post("/api/v1/environments/{environmentId}/release", request), { success: t("environments.released") }).then(done);
            }}
          >
            {t("environments.release")}
          </Button>
        </Stack>
      ) : (
        <FormField htmlFor="env-keep-reason" label={t("environments.keep.reason")} error={change.fields.reason}>
          <Stack direction="horizontal">
            <Input
              id="env-keep-reason"
              value={reason}
              maxLength={200}
              onChange={(event) => {
                setReason(event.target.value);
              }}
            />
            <Button
              variant="outline"
              size="sm"
              disabled={change.pending || reason.trim() === ""}
              onClick={() => {
                void change
                  .run(() => client.post("/api/v1/environments/{environmentId}/keep", { ...request, body: { reason: reason.trim() } }), { success: t("environments.kept") })
                  .then(done);
              }}
            >
              {t("environments.keep")}
            </Button>
          </Stack>
        </FormField>
      )}
      {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
    </Stack>
  );
}

/** Redeploy (a running environment) or Start (a stopped one) with other refs. */
function RefsPart(props: { readonly environment: EnvironmentRecord; readonly onChanged: () => void }): ReactNode {
  const t = useT();
  const [open, setOpen] = useState(false);
  const environment = props.environment;
  const last = environment.lastDeployment;
  const mode = environment.wantedState === "running" ? "redeploy" : environment.wantedState === "stopped" ? "start" : undefined;
  if (mode === undefined || last === undefined || last === null) {
    return null;
  }
  return (
    <Stack>
      <Stack direction="horizontal">
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            setOpen(!open);
          }}
        >
          {t(mode === "redeploy" ? "environments.redeploy" : "environments.startWith")}
        </Button>
      </Stack>
      {open ? (
        <RefsForm
          mode={mode}
          environment={environment}
          slots={last.slots}
          onDone={() => {
            setOpen(false);
            props.onChanged();
          }}
        />
      ) : null}
    </Stack>
  );
}

/** The preview of what the environment would get now, and with other refs (a person who may change the environment). */
function PreviewPart(props: { readonly environment: EnvironmentRecord }): ReactNode {
  const t = useT();
  const [previewing, setPreviewing] = useState(false);
  const [choosingRefs, setChoosingRefs] = useState(false);
  const [previewRefs, setPreviewRefs] = useState<PreviewComponents | null>(null);
  const environment = props.environment;
  const last = environment.lastDeployment;
  return (
    <Stack>
      <Stack direction="horizontal">
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            setPreviewing(!previewing);
            setPreviewRefs(null); // a preview that is opened again is the one of now, never a stale one with other refs
            setChoosingRefs(false);
          }}
        >
          {t(previewing ? "environments.preview.hide" : "environments.preview")}
        </Button>
        {previewing && last !== undefined && last !== null ? (
          <Allowed permission="Environments.Environments.ChangeOwn">
            <Button
              variant="outline"
              size="sm"
              onClick={() => {
                setChoosingRefs(!choosingRefs);
              }}
            >
              {t("environments.previewWith")}
            </Button>
          </Allowed>
        ) : null}
        {previewing && previewRefs !== null ? (
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              setPreviewRefs(null);
              setChoosingRefs(false);
            }}
          >
            {t("environments.previewNow")}
          </Button>
        ) : null}
      </Stack>
      {choosingRefs && previewing && last !== undefined && last !== null ? (
        <RefsForm
          mode="preview"
          environment={environment}
          slots={last.slots}
          onPreview={(components) => {
            setPreviewRefs(components);
            setChoosingRefs(false);
          }}
          onDone={() => {
            setChoosingRefs(false);
          }}
        />
      ) : null}
      {previewing ? <PreviewPanel id={environment.id} version={environment.version} components={previewRefs} /> : null}
    </Stack>
  );
}

/** The links of a running environment, one per exposed component. */
function LinksPart(props: { readonly environment: EnvironmentRecord }): ReactNode {
  const t = useT();
  const { links, wantedState } = props.environment;
  if (links === undefined || links === null || links.length === 0 || wantedState === "destroyed") {
    return null;
  }
  return (
    <Stack as="ul" gap="sm" aria-label={t("environments.links")}>
      {links.map((link) => (
        <li key={link.component}>
          <Link href={link.url} target="_blank" rel="noopener noreferrer">
            {`${link.component}: ${link.url}`}
          </Link>
        </li>
      ))}
    </Stack>
  );
}

/** The last deployment: its state and times, its refs, its log and the error text of a failure. */
function LastDeployment(props: { readonly environment: EnvironmentRecord }): ReactNode {
  const t = useT();
  const date = useDate();
  const environment = props.environment;
  const last = environment.lastDeployment;
  if (last === undefined || last === null) {
    return null;
  }
  return (
    <Section level={3} title={t("environments.lastDeployment", { sequence: last.sequence })}>
      <DetailList>
        <Detail label={t("environments.field.state")}>
          <Badge>{stateLabel(t, last.state)}</Badge>
        </Detail>
        <Detail label={t("environments.field.requested")}>{date(last.requestedAt)}</Detail>
        <Detail label={t("environments.field.finished")}>{date(last.finishedAt)}</Detail>
      </DetailList>
      <RefsList slots={last.slots} />
      <LogPanel environmentId={environment.id} deploymentId={last.id} version={last.finishedAt ?? last.state} />
      {last.failureSummary === null || last.failureSummary === undefined ? null : <ErrorText title={last.failureCode ?? ""} value={last.failureSummary} />}
    </Section>
  );
}

/** The report on the engine (PRD M1): what the engine has under Branchyard's names and Branchyard has no record of, and what Branchyard records and the engine lacks, as the daily job last found it. It only reports. */
export function EngineReportPage(): ReactNode {
  const t = useT();
  const client = useAppClient();
  const date = useDate();
  const { result, reload } = useResource((signal) => client.get("/api/v1/environment-engine-report", { signal }), [client]);
  const test = useChange();
  const [tested, setTested] = useState<string | undefined>(undefined);
  let body: ReactNode;
  if (result.state === "loading") {
    body = <Spinner label={t("shell.loading")} />;
  } else if (result.state === "failed") {
    body = <ProblemAlert problem={result.problem} onRetry={reload} />;
  } else {
    const report = result.value;
    const failed = report.engineError !== null && report.engineError !== undefined;
    body = (
      <Stack>
        {report.ranAt === null || report.ranAt === undefined ? (
          <EmptyState>{t("environments.engineReport.never")}</EmptyState>
        ) : (
          <>
            <Text>{t("environments.engineReport.ranAt", { date: date(report.ranAt) })}</Text>
            {failed ? <ErrorText title={t("environments.engineReport.error")} value={report.engineError ?? ""} /> : null}
            {failed ? <Text>{t("environments.engineReport.unknown")}</Text> : <EngineReportLists report={report} />}
          </>
        )}
        <EngineCleaning report={report} />
      </Stack>
    );
  }
  return (
    <Page title={t("environments.engineReport.title")}>
      <Toolbar>
        <Button variant="outline" onClick={reload}>
          {t("environments.reload")}
        </Button>
        <Allowed permission="Environments.EngineReport.Test">
          <Button
            variant="outline"
            disabled={test.pending}
            onClick={() => {
              setTested(undefined);
              void test.run(() => client.post("/api/v1/environment-engine/test-connection"), {}).then((answer) => {
                if (answer === undefined) return;
                setTested(answer.success ? t("environments.engineTest.ok", { disks: answer.disks }) : t("environments.engineTest.failed", { code: answer.errorCode ?? "?" }));
              });
            }}
          >
            {t("environments.engineTest")}
          </Button>
        </Allowed>
      </Toolbar>
      {test.problem === undefined ? null : <ProblemAlert problem={test.problem} />}
      {tested === undefined ? null : <p role="status">{tested}</p>}
      {body}
    </Page>
  );
}
