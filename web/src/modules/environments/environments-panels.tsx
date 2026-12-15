// The panels of one environment: the log of a deployment, the preview of what it would get now, the refs of a deployment, and the cleaning/report of the engine.
import { useState } from "react";
import type { ReactNode } from "react";
import { ProblemAlert, RecordLink, useDate, useT } from "@eolent/shell";
import { useResource } from "@eolent/shell/data";
import { Alert, AlertDescription, AlertTitle, Button, Section, Spinner, Stack, Text } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";
import { Preformatted } from "../preformatted.tsx";
import type { PreviewComponents } from "./environments-forms.tsx";

/** The refs of a deployment, one line per component. */
export function RefsList(props: { readonly slots: readonly { readonly component: string; readonly branch: string; readonly commit: string; readonly pullRequestNumber?: number | null }[] }): ReactNode {
  const t = useT();
  return (
    <Stack as="ul" gap="sm" aria-label={t("environments.refs")}>
      {props.slots.map((slot) => (
        <li key={slot.component}>
          {`${slot.component}: ${slot.pullRequestNumber === null || slot.pullRequestNumber === undefined ? slot.branch : `#${String(slot.pullRequestNumber)} (${slot.branch})`} @ ${slot.commit.slice(0, 12)}`}
        </li>
      ))}
    </Stack>
  );
}

/** A failure text under its heading (a code, an error), announced as an alert. */
export function ErrorText(props: { readonly title: string; readonly value: string }): ReactNode {
  return (
    <Alert variant="destructive">
      <AlertTitle>{props.title}</AlertTitle>
      <AlertDescription>
        <Preformatted value={props.value} />
      </AlertDescription>
    </Alert>
  );
}

/** The log of a deployment (PRD D2): the end of what the engine said, secrets shown by their names. Read when opened; it is gone after the retention days (PRD M3). */
export function LogPanel(props: { readonly environmentId: string; readonly deploymentId: string; readonly version: string }): ReactNode {
  const t = useT();
  const date = useDate();
  const [open, setOpen] = useState(false);
  return (
    <Stack gap="sm">
      <Stack direction="horizontal">
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            setOpen(!open);
          }}
        >
          {t(open ? "environments.log.hide" : "environments.log")}
        </Button>
      </Stack>
      {open ? <LogText {...props} date={date} /> : null}
    </Stack>
  );
}

function LogText(props: { readonly environmentId: string; readonly deploymentId: string; readonly version: string; readonly date: (value: string | null | undefined) => string }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const { result, reload } = useResource(
    (signal) => client.get("/api/v1/environments/{environmentId}/deployments/{deploymentId}/log", { path: { environmentId: props.environmentId, deploymentId: props.deploymentId }, signal }),
    [client, props.environmentId, props.deploymentId, props.version],
  );
  if (result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (result.state === "failed") {
    return <ProblemAlert problem={result.problem} onRetry={reload} />;
  }
  const log = result.value;
  if (log.logTail === null || log.logTail === undefined) {
    return <Text>{log.logTailClearedAt === null || log.logTailClearedAt === undefined ? t("environments.log.none") : t("environments.log.cleared", { date: props.date(log.logTailClearedAt) })}</Text>;
  }
  return <Preformatted label={t("environments.log")} value={log.logTail} />;
}

/** The preview (PRD D9): the rendering the environment would get if it were deployed now, with the refs resolved again and every secret as a placeholder. It changes nothing. */
export function PreviewPanel(props: { readonly id: string; readonly version: string; readonly components: PreviewComponents | null }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const components = props.components;
  const { result, reload } = useResource(
    (signal) =>
      components === null
        ? client.get("/api/v1/environments/{environmentId}/preview", { path: { environmentId: props.id }, signal })
        : client.post("/api/v1/environments/{environmentId}/preview", { path: { environmentId: props.id }, body: { components }, signal }),
    [client, props.id, props.version, JSON.stringify(components)],
  );
  if (result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (result.state === "failed") {
    return <ProblemAlert problem={result.problem} onRetry={reload} />;
  }
  const preview = result.value;
  return (
    <Section level={3} title={t("environments.preview.title")}>
      <Text>{t("environments.preview.note")}</Text>
      <Stack direction="horizontal">
        <Button variant="outline" size="sm" onClick={reload}>
          {t("environments.reload")}
        </Button>
      </Stack>
      <RefsList slots={preview.slots} />
      <Preformatted label={t("environments.preview.compose")} value={preview.compose} />
    </Section>
  );
}

/** The cleaning of the engine and the use of its data disk (PRD M2): when unused images and the build cache were last removed, and a warning when the disk is over 80 % full. */
export function EngineCleaning(props: {
  readonly report: {
    readonly prunedAt?: string | null;
    readonly pruneError?: string | null;
    readonly disk?: { readonly mount: string; readonly usedGb: number; readonly totalGb: number; readonly percent: number; readonly warning: boolean } | null;
    readonly diskError?: string | null;
  };
}): ReactNode {
  const t = useT();
  const date = useDate();
  const { prunedAt, pruneError, disk, diskError } = props.report;
  return (
    <Section title={t("environments.engineReport.cleaning")}>
      <Text>{prunedAt === null || prunedAt === undefined ? t("environments.engineReport.neverPruned") : t("environments.engineReport.pruned", { date: date(prunedAt) })}</Text>
      {pruneError === null || pruneError === undefined ? null : <ErrorText title={t("environments.engineReport.pruneError")} value={pruneError} />}
      {disk === null || disk === undefined ? null : (
        <Text role={disk.warning ? "alert" : undefined}>
          {t(disk.warning ? "environments.engineReport.diskWarning" : "environments.engineReport.disk", { mount: disk.mount, percent: Math.round(disk.percent * 10) / 10, used: Math.round(disk.usedGb), total: Math.round(disk.totalGb) })}
        </Text>
      )}
      {diskError === null || diskError === undefined ? null : <ErrorText title={t("environments.engineReport.diskError")} value={diskError} />}
    </Section>
  );
}

/** What the engine has that Branchyard has no record of, and what Branchyard records and the engine lacks. */
export function EngineReportLists(props: {
  readonly report: { readonly onlyInEngine: readonly { readonly kind: string; readonly name: string }[]; readonly onlyInRecords: readonly { readonly kind: string; readonly name: string; readonly environmentId: string }[] };
}): ReactNode {
  const t = useT();
  const report = props.report;
  return (
    <>
      <Section title={t("environments.engineReport.onlyInEngine")}>
        <Text>{t("environments.engineReport.onlyInEngineNote")}</Text>
        {report.onlyInEngine.length === 0 ? (
          <Text>{t("environments.engineReport.noneFound")}</Text>
        ) : (
          <Stack as="ul" gap="sm" aria-label={t("environments.engineReport.onlyInEngine")}>
            {report.onlyInEngine.map((item) => (
              <li key={`${item.kind}:${item.name}`}>{`${item.kind}: ${item.name}`}</li>
            ))}
          </Stack>
        )}
      </Section>
      <Section title={t("environments.engineReport.onlyInRecords")}>
        <Text>{t("environments.engineReport.onlyInRecordsNote")}</Text>
        {report.onlyInRecords.length === 0 ? (
          <Text>{t("environments.engineReport.noneFound")}</Text>
        ) : (
          <Stack as="ul" gap="sm" aria-label={t("environments.engineReport.onlyInRecords")}>
            {report.onlyInRecords.map((item) => (
              <li key={`${item.kind}:${item.name}`}>
                {`${item.kind}: ${item.name} `}
                <RecordLink base="/environments" id={item.environmentId} variant="ghost" size="sm">
                  {t("environments.engineReport.open")}
                </RecordLink>
              </li>
            ))}
          </Stack>
        )}
      </Section>
    </>
  );
}
