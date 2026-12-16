// The forms of the Environments screen: the one that deploys a new environment from a published template version (a branch or an open pull request per built component), and the one that
// redeploys, starts or previews an environment with other refs.
import { useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import { ProblemAlert, useT } from "@eolent/shell";
import { useChange, useResource } from "@eolent/shell/data";
import { Button, Checkbox, EmptyState, FormField, Input, Section, Select, Spinner, Stack } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";

/** What is chosen for one built component: its default branch, a typed branch, or an open pull request. */
interface Choice {
  readonly kind: "default" | "branch" | "pullRequest";
  readonly branch: string;
  readonly pullRequestId: string;
  /** For a pull request: keep the commit it has now instead of following its head (PRD L4). */
  readonly pinned: boolean;
}

const defaultChoice: Choice = { kind: "default", branch: "", pullRequestId: "", pinned: false };

/** A branch by name that has no name yet: the request would carry an empty ref, so the form does not send it. */
function hasBlankBranch(choice: Choice): boolean {
  return choice.kind === "branch" && choice.branch.trim() === "";
}

/** The components of a request from the choices: a component left on its default is not listed (a redeploy then keeps its ref, a create runs the default branch). */
function componentsOf(choices: readonly (readonly [string, Choice])[]): { component: string; pullRequestId: string | null; branch: string | null; pinned: boolean | null }[] {
  return choices
    .filter(([, choice]) => choice.kind !== "default")
    .map(([component, choice]) =>
      choice.kind === "pullRequest"
        ? { component, pullRequestId: choice.pullRequestId, branch: null, pinned: choice.pinned }
        : { component, pullRequestId: null, branch: choice.branch.trim(), pinned: null },
    );
}

/** The Deploy form: a published template version, a host name (or the first free one) and a ref per built component. */
export function NewEnvironment(props: { readonly onCreated: (id: string) => void }): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const options = useResource((signal) => client.get("/api/v1/environment-options", { signal }), [client]);
  const [name, setName] = useState("");
  const [versionId, setVersionId] = useState("");
  const [hostName, setHostName] = useState("");
  const [keepReason, setKeepReason] = useState("");
  const [choices, setChoices] = useState<Readonly<Record<string, Choice>>>({});
  if (options.result.state === "loading") {
    return <Spinner label={t("shell.loading")} />;
  }
  if (options.result.state === "failed") {
    return <ProblemAlert problem={options.result.problem} onRetry={options.reload} />;
  }
  const offered = options.result.value.items;
  const version = offered.find((option) => option.versionId === versionId) ?? offered[0];
  const built = version === undefined ? [] : version.components.filter((component) => component.kind === "build");
  const choiceOf = (component: string): Choice => choices[component] ?? defaultChoice;
  const setChoice = (component: string, choice: Partial<Choice>): void => {
    setChoices((all) => ({ ...all, [component]: { ...(all[component] ?? defaultChoice), ...choice } }));
  };
  if (version === undefined) {
    return <EmptyState>{t("environments.noVersions")}</EmptyState>;
  }
  const components = componentsOf(built.map((component) => [component.name, choiceOf(component.name)] as const));
  return (
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          void change
            .run(
              (idempotencyKey) =>
                client.post("/api/v1/environments", {
                  body: { name: name.trim(), templateVersionId: version.versionId, hostName: hostName === "" ? null : hostName, components, ...(keepReason.trim() === "" ? {} : { keepReason: keepReason.trim() }) },
                  headers: { "Idempotency-Key": idempotencyKey },
                }),
              { create: true, success: t("environments.deployed") },
            )
            .then((created) => {
              if (created !== undefined) props.onCreated(created.id);
            });
        }}
      >
        <Stack>
          <FormField htmlFor="env-name" label={t("environments.field.name")} error={change.fields.name}>
            <Input
              id="env-name"
              value={name}
              maxLength={100}
              required
              onChange={(event) => {
                setName(event.target.value);
              }}
            />
          </FormField>
          <FormField htmlFor="env-version" label={t("environments.field.template")}>
            <Select
              id="env-version"
              value={version.versionId}
              onChange={(event) => {
                setVersionId(event.target.value);
                setHostName("");
                setChoices({});
              }}
            >
              {offered.map((option) => (
                <option key={option.versionId} value={option.versionId}>
                  {`${option.templateName} v${String(option.versionNumber)}`}
                </option>
              ))}
            </Select>
          </FormField>
          <FormField htmlFor="env-host" label={t("environments.field.hostName")} error={change.fields.hostName}>
            <Select
              id="env-host"
              value={hostName}
              onChange={(event) => {
                setHostName(event.target.value);
              }}
            >
              <option value="">{t("environments.firstFree")}</option>
              {version.freeHostNames.map((host) => (
                <option key={host} value={host}>
                  {host}
                </option>
              ))}
            </Select>
          </FormField>
          <Allowed permission="Environments.Environments.Keep">
            <FormField htmlFor="env-keep" label={t("environments.keep.optional")} error={change.fields.keepReason}>
              <Input
                id="env-keep"
                value={keepReason}
                maxLength={200}
                onChange={(event) => {
                  setKeepReason(event.target.value);
                }}
              />
            </FormField>
          </Allowed>
          {built.map((component) => (
            <ComponentRef
              key={`${version.versionId}-${component.name}`}
              name={component.name}
              projectId={component.projectId ?? ""}
              defaultLabel={t("environments.defaultBranch", { branch: component.defaultBranch ?? "" })}
              choice={choiceOf(component.name)}
              onChange={(choice) => {
                setChoice(component.name, choice);
              }}
            />
          ))}
          {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
          <Button type="submit" disabled={change.pending || name.trim() === "" || built.some((component) => hasBlankBranch(choiceOf(component.name)))}>
            {t(change.pending ? "environments.deploying" : "environments.deploy")}
          </Button>
        </Stack>
      </form>
  );
}

/** The ref of one built component: the default branch, a branch typed by name, or one of the open pull requests the sources module lists for its project. */
function ComponentRef(props: {
  readonly name: string;
  readonly projectId: string;
  readonly defaultLabel: string;
  /** The pull request the slot has now and whether it is pinned (a redeploy form): choosing the same pull request again keeps its pin. */
  readonly current?: { readonly pullRequestId: string | null | undefined; readonly pinned: boolean };
  readonly choice: Choice;
  readonly onChange: (choice: Partial<Choice>) => void;
}): ReactNode {
  const t = useT();
  const client = useAppClient();
  const pullRequests = useResource(
    (signal) => client.get("/api/v1/pull-requests", { query: { limit: 100 }, filter: { state: "open", projectId: props.projectId }, signal }),
    [client, props.projectId],
  );
  const open = pullRequests.result.state === "done" ? pullRequests.result.value.items.filter((pullRequest) => !pullRequest.isFromFork) : [];
  const id = `env-ref-${props.name}`;
  const value = props.choice.kind === "pullRequest" ? `pr:${props.choice.pullRequestId}` : props.choice.kind;
  return (
    <FormField htmlFor={id} label={t("environments.component", { component: props.name })}>
      <Stack direction="horizontal">
        <Select
          id={id}
          value={value}
          onChange={(event) => {
            const chosen = event.target.value;
            if (chosen.startsWith("pr:")) props.onChange({ kind: "pullRequest", pullRequestId: chosen.slice(3), pinned: props.current?.pullRequestId === chosen.slice(3) ? props.current.pinned : props.choice.pinned });
            else props.onChange({ kind: chosen === "branch" ? "branch" : "default", pinned: false });
          }}
        >
          <option value="default">{props.defaultLabel}</option>
          <option value="branch">{t("environments.typedBranch")}</option>
          {open.map((pullRequest) => (
            <option key={pullRequest.id} value={`pr:${pullRequest.id}`}>
              {`#${String(pullRequest.number)} ${pullRequest.title} (${pullRequest.sourceBranch})`}
            </option>
          ))}
        </Select>
        {props.choice.kind === "pullRequest" ? (
          <label>
            <Checkbox
              checked={props.choice.pinned}
              onChange={(event) => {
                props.onChange({ pinned: event.target.checked });
              }}
            />
            {t("environments.pin")}
          </label>
        ) : null}
        {props.choice.kind === "branch" ? (
          <Input
            aria-label={t("environments.branchOf", { component: props.name })}
            value={props.choice.branch}
            maxLength={255}
            onChange={(event) => {
              props.onChange({ branch: event.target.value });
            }}
          />
        ) : null}
      </Stack>
    </FormField>
  );
}

/** The refs a preview is asked for: the components of a redeploy request. */
export type PreviewComponents = { component: string; pullRequestId: string | null; branch: string | null; pinned: boolean | null }[];

/** Redeploy (PRD L5) or Start (PRD E6) with other refs: another deployment, with the refs of the last one resolved again, or with other ones chosen here (a branch, or a pull request that follows or is pinned). */
export function RefsForm(props: {
  readonly mode: "redeploy" | "start" | "preview";
  /** Preview mode: the chosen refs go to the preview instead of to a deployment. */
  readonly onPreview?: (components: PreviewComponents) => void;
  readonly environment: { readonly id: string; readonly version: string };
  readonly slots: readonly { readonly component: string; readonly projectId: string; readonly branch: string; readonly pullRequestId?: string | null; readonly pinned: boolean }[];
  readonly onDone: () => void;
}): ReactNode {
  const t = useT();
  const client = useAppClient();
  const change = useChange();
  const [choices, setChoices] = useState<Readonly<Record<string, Choice>>>({});
  const choiceOf = (component: string): Choice => choices[component] ?? defaultChoice;
  return (
    <Section level={3} title={t(props.mode === "start" ? "environments.start.title" : props.mode === "preview" ? "environments.previewWith.title" : "environments.redeploy.title")}>
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          if (props.mode === "preview") {
            props.onPreview?.(componentsOf(props.slots.map((slot) => [slot.component, choiceOf(slot.component)] as const)));
            return;
          }
          void change
            .run(
              () =>
                client.post(`/api/v1/environments/{environmentId}/${props.mode}` as "/api/v1/environments/{environmentId}/redeploy", {
                  path: { environmentId: props.environment.id },
                  headers: { "If-Match": ifMatch(props.environment) },
                  body: { components: componentsOf(props.slots.map((slot) => [slot.component, choiceOf(slot.component)] as const)) },
                }),
              { success: t(props.mode === "start" ? "environments.startRequested" : "environments.deployed") },
            )
            .then((done) => {
              if (done !== undefined) props.onDone();
            });
        }}
      >
        <Stack>
          {props.slots.map((slot) => (
            <ComponentRef
              key={slot.component}
              name={slot.component}
              projectId={slot.projectId}
              defaultLabel={t("environments.keepRef", { branch: slot.branch })}
              current={{ pullRequestId: slot.pullRequestId, pinned: slot.pinned }}
              choice={choiceOf(slot.component)}
              onChange={(choice) => {
                setChoices((all) => ({ ...all, [slot.component]: { ...(all[slot.component] ?? defaultChoice), ...choice } }));
              }}
            />
          ))}
          {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
          <Button type="submit" disabled={change.pending || props.slots.some((slot) => hasBlankBranch(choiceOf(slot.component)))}>
            {t(change.pending ? "environments.deploying" : props.mode === "preview" ? "environments.previewWith.show" : "environments.deploy")}
          </Button>
        </Stack>
      </form>
    </Section>
  );
}
