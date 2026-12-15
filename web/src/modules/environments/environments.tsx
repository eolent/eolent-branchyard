// The Environments screen: the list of environments, the form that deploys a new one from a published template version (a branch or an open pull request per built component), and the detail of one
// with its state, its last deployment, the error text of a failure and Destroy.
import { useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { Allowed } from "@eolent/core/react";
import {
    ProblemAlert,
    RecordLink,
    useAsk,
    useCreateRequest,
    useDate,
    useGridLabels,
    useSelectedRecord,
    useT,
} from "@eolent/shell";
import { useChange, useList, useResource } from "@eolent/shell/data";
import {
    Badge,
    Button,
    Checkbox,
    DataGrid,
    EmptyState,
    FormField,
    Input,
    LoadMore,
    Page,
    Section,
    Select,
    Spinner,
    Stack,
    Toolbar,
} from "@eolent/ui";
import type { GridColumn } from "@eolent/ui";
import { useAppClient } from "../../client-context.tsx";

/** The states the API uses; an unknown one is shown as it is. */
const knownStates = new Set([
    "unknown",
    "creating",
    "running",
    "degraded",
    "stopped",
    "failed",
    "destroyed",
    "queued",
    "building",
    "succeeded",
    "cancelled",
]);

function stateLabel(t: (key: string) => string, state: string): string {
    return knownStates.has(state) ? t(`environments.state.${state}`) : state;
}

/** The environments: a list, the New environment form, and the detail of the selected one (`/environments/<id>`). */
export function EnvironmentsPage(): ReactNode {
    const t = useT();
    const client = useAppClient();
    const date = useDate();
    const labels = useGridLabels();
    const [selected, setSelected] = useSelectedRecord("/environments");
    const [creating, setCreating] = useState(false);
    useCreateRequest(() => {
        setCreating(true);
    });
    const list = useList(
        (cursor, signal) =>
            client.get("/api/v1/environments", {
                query: {
                    limit: 25,
                    ...(cursor === undefined ? {} : { cursor }),
                },
                signal,
            }),
        [client],
    );
    type Row = (typeof list.items)[number];
    const columns: GridColumn<Row>[] = [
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
                        setSelected(environment.id);
                    }}
                >
                    {environment.name}
                </RecordLink>
            ),
        },
        {
            id: "hostName",
            header: t("environments.field.hostName"),
            cell: (environment) => environment.hostName,
        },
        {
            id: "template",
            header: t("environments.field.template"),
            cell: (environment) =>
                `${environment.templateName} v${String(environment.templateVersionNumber)}`,
        },
        {
            id: "state",
            header: t("environments.field.state"),
            cell: (environment) => (
                <Badge>{stateLabel(t, environment.observedState)}</Badge>
            ),
        },
        {
            id: "created",
            header: t("environments.field.created"),
            cell: (environment) => date(environment.createdAt),
        },
    ];
    const detail = creating ? (
        <NewEnvironment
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
        <EnvironmentDetail
            key={selected}
            id={selected}
            onChanged={list.reload}
            onClose={() => {
                setSelected(undefined);
            }}
        />
    );
    return (
        <Page title={t("environments.title")} detail={detail}>
            <Toolbar>
                <Allowed permission="Environments.Environments.Create">
                    <Button
                        onClick={() => {
                            setSelected(undefined);
                            setCreating(true);
                        }}
                    >
                        {t("environments.new")}
                    </Button>
                </Allowed>
                <Button variant="outline" onClick={list.reload}>
                    {t("environments.reload")}
                </Button>
            </Toolbar>
            {list.problem === undefined ? null : (
                <ProblemAlert problem={list.problem} onRetry={list.reload} />
            )}
            <DataGrid
                columns={columns}
                rows={list.items}
                getRowId={(environment) => environment.id}
                labels={labels}
                selectedId={selected}
                loading={list.loading}
                empty={
                    list.problem === undefined ? (
                        <EmptyState>{t("environments.none")}</EmptyState>
                    ) : undefined
                }
            />
            <LoadMore
                hasMore={list.hasMore}
                loading={list.loading}
                onMore={list.more}
                label={t("environments.more")}
                loadingLabel={t("shell.loading")}
            />
        </Page>
    );
}

/** The report on the engine (PRD M1): what the engine has under Branchyard's names and Branchyard has no record of, and what Branchyard records and the engine lacks, as the daily job last found it. It only reports. */
export function EngineReportPage(): ReactNode {
    const t = useT();
    const client = useAppClient();
    const date = useDate();
    const { result, reload } = useResource(
        (signal) => client.get("/api/v1/environment-engine-report", { signal }),
        [client],
    );
    let body: ReactNode;
    if (result.state === "loading") {
        body = <Spinner label={t("shell.loading")} />;
    } else if (result.state === "failed") {
        body = <ProblemAlert problem={result.problem} onRetry={reload} />;
    } else {
        const report = result.value;
        body =
            report.ranAt === null || report.ranAt === undefined ? (
                <EmptyState>{t("environments.engineReport.never")}</EmptyState>
            ) : (
                <Stack>
                    <p>
                        {t("environments.engineReport.ranAt", {
                            date: date(report.ranAt),
                        })}
                    </p>
                    {report.engineError === null ||
                    report.engineError === undefined ? null : (
                        <div role="alert">
                            <strong>
                                {t("environments.engineReport.error")}
                            </strong>
                            <pre style={{ whiteSpace: "pre-wrap" }}>
                                {report.engineError}
                            </pre>
                        </div>
                    )}
                    {report.engineError === null ||
                    report.engineError === undefined ? (
                        <>
                            <Section
                                title={t(
                                    "environments.engineReport.onlyInEngine",
                                )}
                            >
                                <p>
                                    {t(
                                        "environments.engineReport.onlyInEngineNote",
                                    )}
                                </p>
                                {report.onlyInEngine.length === 0 ? (
                                    <p>
                                        {t(
                                            "environments.engineReport.noneFound",
                                        )}
                                    </p>
                                ) : (
                                    <ul
                                        aria-label={t(
                                            "environments.engineReport.onlyInEngine",
                                        )}
                                    >
                                        {report.onlyInEngine.map((item) => (
                                            <li
                                                key={`${item.kind}:${item.name}`}
                                            >{`${item.kind}: ${item.name}`}</li>
                                        ))}
                                    </ul>
                                )}
                            </Section>
                            <Section
                                title={t(
                                    "environments.engineReport.onlyInRecords",
                                )}
                            >
                                <p>
                                    {t(
                                        "environments.engineReport.onlyInRecordsNote",
                                    )}
                                </p>
                                {report.onlyInRecords.length === 0 ? (
                                    <p>
                                        {t(
                                            "environments.engineReport.noneFound",
                                        )}
                                    </p>
                                ) : (
                                    <ul
                                        aria-label={t(
                                            "environments.engineReport.onlyInRecords",
                                        )}
                                    >
                                        {report.onlyInRecords.map((item) => (
                                            <li
                                                key={`${item.kind}:${item.name}`}
                                            >
                                                {`${item.kind}: ${item.name} `}
                                                <RecordLink
                                                    base="/environments"
                                                    id={item.environmentId}
                                                    variant="ghost"
                                                    size="sm"
                                                >
                                                    {t(
                                                        "environments.engineReport.open",
                                                    )}
                                                </RecordLink>
                                            </li>
                                        ))}
                                    </ul>
                                )}
                            </Section>
                        </>
                    ) : (
                        <p>{t("environments.engineReport.unknown")}</p>
                    )}
                </Stack>
            );
    }
    return (
        <Page title={t("environments.engineReport.title")}>
            <Toolbar>
                <Button variant="outline" onClick={reload}>
                    {t("environments.reload")}
                </Button>
            </Toolbar>
            {body}
        </Page>
    );
}

/** What is chosen for one built component: its default branch, a typed branch, or an open pull request. */
interface Choice {
    readonly kind: "default" | "branch" | "pullRequest";
    readonly branch: string;
    readonly pullRequestId: string;
    /** For a pull request: keep the commit it has now instead of following its head (PRD L4). */
    readonly pinned: boolean;
}

const defaultChoice: Choice = {
    kind: "default",
    branch: "",
    pullRequestId: "",
    pinned: false,
};

/** A branch by name that has no name yet: the request would carry an empty ref, so the form does not send it. */
function hasBlankBranch(choice: Choice): boolean {
    return choice.kind === "branch" && choice.branch.trim() === "";
}

/** The components of a request from the choices: a component left on its default is not listed (a redeploy then keeps its ref, a create runs the default branch). */
function componentsOf(
    choices: readonly (readonly [string, Choice])[],
): {
    component: string;
    pullRequestId: string | null;
    branch: string | null;
    pinned: boolean | null;
}[] {
    return choices
        .filter(([, choice]) => choice.kind !== "default")
        .map(([component, choice]) =>
            choice.kind === "pullRequest"
                ? {
                      component,
                      pullRequestId: choice.pullRequestId,
                      branch: null,
                      pinned: choice.pinned,
                  }
                : {
                      component,
                      pullRequestId: null,
                      branch: choice.branch.trim(),
                      pinned: null,
                  },
        );
}

/** The Deploy form: a published template version, a host name (or the first free one) and a ref per built component. */
function NewEnvironment(props: {
    readonly onClose: () => void;
    readonly onCreated: (id: string) => void;
}): ReactNode {
    const t = useT();
    const client = useAppClient();
    const change = useChange();
    const options = useResource(
        (signal) => client.get("/api/v1/environment-options", { signal }),
        [client],
    );
    const [name, setName] = useState("");
    const [versionId, setVersionId] = useState("");
    const [hostName, setHostName] = useState("");
    const [choices, setChoices] = useState<Readonly<Record<string, Choice>>>(
        {},
    );
    if (options.result.state === "loading") {
        return <Spinner label={t("shell.loading")} />;
    }
    if (options.result.state === "failed") {
        return (
            <ProblemAlert
                problem={options.result.problem}
                onRetry={options.reload}
            />
        );
    }
    const offered = options.result.value.items;
    const version =
        offered.find((option) => option.versionId === versionId) ?? offered[0];
    const built =
        version === undefined
            ? []
            : version.components.filter(
                  (component) => component.kind === "build",
              );
    const choiceOf = (component: string): Choice =>
        choices[component] ?? defaultChoice;
    const setChoice = (component: string, choice: Partial<Choice>): void => {
        setChoices((all) => ({
            ...all,
            [component]: { ...(all[component] ?? defaultChoice), ...choice },
        }));
    };
    const close = (
        <Button variant="outline" size="sm" onClick={props.onClose}>
            {t("environments.close")}
        </Button>
    );
    if (version === undefined) {
        return (
            <Section title={t("environments.new")} actions={close}>
                <EmptyState>{t("environments.noVersions")}</EmptyState>
            </Section>
        );
    }
    const components = componentsOf(
        built.map(
            (component) => [component.name, choiceOf(component.name)] as const,
        ),
    );
    return (
        <Section title={t("environments.new")} actions={close}>
            <form
                noValidate
                onSubmit={(event) => {
                    event.preventDefault();
                    void change
                        .run(
                            (idempotencyKey) =>
                                client.post("/api/v1/environments", {
                                    body: {
                                        name: name.trim(),
                                        templateVersionId: version.versionId,
                                        hostName:
                                            hostName === "" ? null : hostName,
                                        components,
                                    },
                                    headers: {
                                        "Idempotency-Key": idempotencyKey,
                                    },
                                }),
                            {
                                create: true,
                                success: t("environments.deployed"),
                            },
                        )
                        .then((created) => {
                            if (created !== undefined)
                                props.onCreated(created.id);
                        });
                }}
            >
                <Stack>
                    <FormField
                        htmlFor="env-name"
                        label={t("environments.field.name")}
                        error={change.fields.name}
                    >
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
                    <FormField
                        htmlFor="env-version"
                        label={t("environments.field.template")}
                    >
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
                                <option
                                    key={option.versionId}
                                    value={option.versionId}
                                >
                                    {`${option.templateName} v${String(option.versionNumber)}`}
                                </option>
                            ))}
                        </Select>
                    </FormField>
                    <FormField
                        htmlFor="env-host"
                        label={t("environments.field.hostName")}
                        error={change.fields.hostName}
                    >
                        <Select
                            id="env-host"
                            value={hostName}
                            onChange={(event) => {
                                setHostName(event.target.value);
                            }}
                        >
                            <option value="">
                                {t("environments.firstFree")}
                            </option>
                            {version.freeHostNames.map((host) => (
                                <option key={host} value={host}>
                                    {host}
                                </option>
                            ))}
                        </Select>
                    </FormField>
                    {built.map((component) => (
                        <ComponentRef
                            key={`${version.versionId}-${component.name}`}
                            name={component.name}
                            projectId={component.projectId ?? ""}
                            defaultLabel={t("environments.defaultBranch", {
                                branch: component.defaultBranch ?? "",
                            })}
                            choice={choiceOf(component.name)}
                            onChange={(choice) => {
                                setChoice(component.name, choice);
                            }}
                        />
                    ))}
                    {change.problem === undefined ? null : (
                        <ProblemAlert problem={change.problem} />
                    )}
                    <Button
                        type="submit"
                        disabled={
                            change.pending ||
                            name.trim() === "" ||
                            built.some((component) =>
                                hasBlankBranch(choiceOf(component.name)),
                            )
                        }
                    >
                        {t(
                            change.pending
                                ? "environments.deploying"
                                : "environments.deploy",
                        )}
                    </Button>
                </Stack>
            </form>
        </Section>
    );
}

/** The ref of one built component: the default branch, a branch typed by name, or one of the open pull requests the sources module lists for its project. */
function ComponentRef(props: {
    readonly name: string;
    readonly projectId: string;
    readonly defaultLabel: string;
    /** The pull request the slot has now and whether it is pinned (a redeploy form): choosing the same pull request again keeps its pin. */
    readonly current?: {
        readonly pullRequestId: string | null | undefined;
        readonly pinned: boolean;
    };
    readonly choice: Choice;
    readonly onChange: (choice: Partial<Choice>) => void;
}): ReactNode {
    const t = useT();
    const client = useAppClient();
    const pullRequests = useResource(
        (signal) =>
            client.get("/api/v1/pull-requests", {
                query: { limit: 100 },
                filter: { state: "open", projectId: props.projectId },
                signal,
            }),
        [client, props.projectId],
    );
    const open =
        pullRequests.result.state === "done"
            ? pullRequests.result.value.items.filter(
                  (pullRequest) => !pullRequest.isFromFork,
              )
            : [];
    const id = `env-ref-${props.name}`;
    const value =
        props.choice.kind === "pullRequest"
            ? `pr:${props.choice.pullRequestId}`
            : props.choice.kind;
    return (
        <FormField
            htmlFor={id}
            label={t("environments.component", { component: props.name })}
        >
            <Stack direction="horizontal">
                <Select
                    id={id}
                    value={value}
                    onChange={(event) => {
                        const chosen = event.target.value;
                        if (chosen.startsWith("pr:"))
                            props.onChange({
                                kind: "pullRequest",
                                pullRequestId: chosen.slice(3),
                                pinned:
                                    props.current?.pullRequestId ===
                                    chosen.slice(3)
                                        ? props.current.pinned
                                        : props.choice.pinned,
                            });
                        else
                            props.onChange({
                                kind:
                                    chosen === "branch" ? "branch" : "default",
                                pinned: false,
                            });
                    }}
                >
                    <option value="default">{props.defaultLabel}</option>
                    <option value="branch">
                        {t("environments.typedBranch")}
                    </option>
                    {open.map((pullRequest) => (
                        <option
                            key={pullRequest.id}
                            value={`pr:${pullRequest.id}`}
                        >
                            {`#${String(pullRequest.number)} ${pullRequest.title} (${pullRequest.sourceBranch})`}
                        </option>
                    ))}
                </Select>
                {props.choice.kind === "pullRequest" ? (
                    <label>
                        <Checkbox
                            checked={props.choice.pinned}
                            onChange={(event) => {
                                props.onChange({
                                    pinned: event.target.checked,
                                });
                            }}
                        />
                        {t("environments.pin")}
                    </label>
                ) : null}
                {props.choice.kind === "branch" ? (
                    <Input
                        aria-label={t("environments.branchOf", {
                            component: props.name,
                        })}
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

/** One environment: its state, links, last deployment with the error text of a failure, and Destroy. */
function EnvironmentDetail(props: {
    readonly id: string;
    readonly onChanged: () => void;
    readonly onClose: () => void;
}): ReactNode {
    const t = useT();
    const client = useAppClient();
    const date = useDate();
    const change = useChange();
    const [ask, dialog] = useAsk();
    const [extendBy, setExtendBy] = useState(3);
    const [previewing, setPreviewing] = useState(false);
    const [redeploying, setRedeploying] = useState(false);
    const { result, reload } = useResource(
        (signal) =>
            client.get("/api/v1/environments/{environmentId}", {
                path: { environmentId: props.id },
                signal,
            }),
        [client, props.id],
    );
    if (result.state === "loading") {
        return <Spinner label={t("shell.loading")} />;
    }
    if (result.state === "failed") {
        return <ProblemAlert problem={result.problem} onRetry={reload} />;
    }
    const environment = result.value;
    const last = environment.lastDeployment;
    const rows: readonly (readonly [string, string])[] = [
        [
            t("environments.field.state"),
            stateLabel(t, environment.observedState),
        ],
        [t("environments.field.hostName"), environment.hostName],
        [
            t("environments.field.template"),
            `${environment.templateName} v${String(environment.templateVersionNumber)}`,
        ],
        [
            t("environments.field.expires"),
            environment.wantedState === "running"
                ? `${date(environment.expiresAt)} (${t("environments.workdaysLeft", { count: environment.workdaysLeft })})`
                : "",
        ],
        [t("environments.field.destroyAt"), date(environment.destroyAt)],
        [
            t("environments.field.queue"),
            environment.queuePosition === null ||
            environment.queuePosition === undefined
                ? ""
                : t("environments.queuePosition", {
                      position: environment.queuePosition,
                  }),
        ],
        [t("environments.field.observedAt"), date(environment.observedAt)],
        [t("environments.field.note"), environment.observationNote ?? ""],
        [
            t("environments.field.followNotice"),
            environment.followNotice === null ||
            environment.followNotice === undefined
                ? ""
                : t("environments.followNotice", {
                      notice: environment.followNotice,
                  }),
        ],
        [t("environments.field.created"), date(environment.createdAt)],
        [t("environments.field.destroyed"), date(environment.destroyedAt)],
    ];
    const destroying = environment.wantedState === "destroyed";
    const running = environment.wantedState === "running";
    const stopped = environment.wantedState === "stopped";
    const lifecycle = (
        path: "stop" | "start" | "extend",
        body: Record<string, unknown> | undefined,
        success: string,
    ): void => {
        void change
            .run(
                () =>
                    client.post(
                        `/api/v1/environments/{environmentId}/${path}` as "/api/v1/environments/{environmentId}/stop",
                        {
                            path: { environmentId: environment.id },
                            headers: { "If-Match": ifMatch(environment) },
                            ...(body === undefined ? {} : { body }),
                        } as never,
                    ),
                { success },
            )
            .then((done) => {
                if (done === undefined) return;
                reload();
                props.onChanged();
            });
    };
    return (
        <Section
            title={environment.name}
            actions={
                <Stack direction="horizontal">
                    <Button variant="outline" size="sm" onClick={reload}>
                        {t("environments.reload")}
                    </Button>
                    {destroying ? null : (
                        <Allowed permission="Environments.Preview.Read">
                            <Button
                                variant="outline"
                                size="sm"
                                onClick={() => {
                                    setPreviewing(!previewing);
                                }}
                            >
                                {t(
                                    previewing
                                        ? "environments.preview.hide"
                                        : "environments.preview",
                                )}
                            </Button>
                        </Allowed>
                    )}
                    {running ? (
                        <Allowed permission="Environments.Environments.ChangeOwn">
                            <Button
                                variant="outline"
                                size="sm"
                                disabled={change.pending}
                                onClick={() => {
                                    setRedeploying(!redeploying);
                                }}
                            >
                                {t("environments.redeploy")}
                            </Button>
                            <Select
                                aria-label={t("environments.extendBy")}
                                value={String(extendBy)}
                                onChange={(event) => {
                                    setExtendBy(Number(event.target.value));
                                }}
                            >
                                {[1, 2, 3, 5].map((days) => (
                                    <option key={days} value={String(days)}>
                                        {t("environments.workdays", {
                                            count: days,
                                        })}
                                    </option>
                                ))}
                            </Select>
                            <Button
                                variant="outline"
                                size="sm"
                                disabled={change.pending}
                                onClick={() => {
                                    lifecycle(
                                        "extend",
                                        { workdays: extendBy },
                                        t("environments.extended"),
                                    );
                                }}
                            >
                                {t("environments.extend")}
                            </Button>
                            <Button
                                variant="outline"
                                size="sm"
                                disabled={change.pending}
                                onClick={() => {
                                    lifecycle(
                                        "stop",
                                        undefined,
                                        t("environments.stopRequested"),
                                    );
                                }}
                            >
                                {t("environments.stop")}
                            </Button>
                        </Allowed>
                    ) : null}
                    {stopped ? (
                        <Allowed permission="Environments.Environments.ChangeOwn">
                            <Button
                                variant="outline"
                                size="sm"
                                disabled={change.pending}
                                onClick={() => {
                                    lifecycle(
                                        "start",
                                        {},
                                        t("environments.startRequested"),
                                    );
                                }}
                            >
                                {t("environments.start")}
                            </Button>
                        </Allowed>
                    ) : null}
                    {destroying ? null : (
                        <Allowed permission="Environments.Environments.ChangeOwn">
                            <Button
                                variant="destructive"
                                size="sm"
                                disabled={change.pending}
                                onClick={() => {
                                    ask(
                                        {
                                            title: t(
                                                "environments.destroy.title",
                                                { name: environment.name },
                                            ),
                                            detail: t(
                                                "environments.destroy.detail",
                                            ),
                                            confirmLabel: t(
                                                "environments.destroy",
                                            ),
                                            cancelLabel: t(
                                                "environments.cancel",
                                            ),
                                            destructive: true,
                                        },
                                        () => {
                                            void change
                                                .run(
                                                    () =>
                                                        client.post(
                                                            "/api/v1/environments/{environmentId}/destroy",
                                                            {
                                                                path: {
                                                                    environmentId:
                                                                        environment.id,
                                                                },
                                                                headers: {
                                                                    "If-Match":
                                                                        ifMatch(
                                                                            environment,
                                                                        ),
                                                                },
                                                            },
                                                        ),
                                                    {
                                                        success: t(
                                                            "environments.destroyRequested",
                                                        ),
                                                    },
                                                )
                                                .then((done) => {
                                                    if (done === undefined)
                                                        return;
                                                    reload();
                                                    props.onChanged();
                                                });
                                        },
                                    );
                                }}
                            >
                                {t("environments.destroy")}
                            </Button>
                        </Allowed>
                    )}
                    <Button variant="outline" size="sm" onClick={props.onClose}>
                        {t("environments.close")}
                    </Button>
                </Stack>
            }
        >
            {dialog}
            {change.problem === undefined ? null : (
                <ProblemAlert problem={change.problem} />
            )}
            {redeploying && running && last !== undefined && last !== null ? (
                <RedeployForm
                    environment={environment}
                    slots={last.slots}
                    onDone={() => {
                        setRedeploying(false);
                        reload();
                        props.onChanged();
                    }}
                />
            ) : null}
            {previewing && !destroying ? (
                <PreviewPanel
                    id={environment.id}
                    version={environment.version}
                />
            ) : null}
            <dl>
                {rows.map(([label, value]) => (
                    <div key={label}>
                        <dt>{label}</dt>
                        <dd>{value}</dd>
                    </div>
                ))}
            </dl>
            {environment.links === undefined ||
            environment.links === null ||
            environment.links.length === 0 ||
            destroying ? null : (
                <ul aria-label={t("environments.links")}>
                    {environment.links.map((link) => (
                        <li key={link.component}>
                            <a
                                href={link.url}
                                target="_blank"
                                rel="noopener noreferrer"
                            >
                                {`${link.component}: ${link.url}`}
                            </a>
                        </li>
                    ))}
                </ul>
            )}
            {last === undefined || last === null ? null : (
                <Section
                    title={t("environments.lastDeployment", {
                        sequence: last.sequence,
                    })}
                >
                    <dl>
                        <div>
                            <dt>{t("environments.field.state")}</dt>
                            <dd>
                                <Badge>{stateLabel(t, last.state)}</Badge>
                            </dd>
                        </div>
                        <div>
                            <dt>{t("environments.field.requested")}</dt>
                            <dd>{date(last.requestedAt)}</dd>
                        </div>
                        <div>
                            <dt>{t("environments.field.finished")}</dt>
                            <dd>{date(last.finishedAt)}</dd>
                        </div>
                    </dl>
                    <ul aria-label={t("environments.refs")}>
                        {last.slots.map((slot) => (
                            <li key={slot.component}>
                                {`${slot.component}: ${slot.pullRequestNumber === null || slot.pullRequestNumber === undefined ? slot.branch : `#${String(slot.pullRequestNumber)} (${slot.branch})`} @ ${slot.commit.slice(0, 12)}`}
                            </li>
                        ))}
                    </ul>
                    <LogPanel
                        environmentId={environment.id}
                        deploymentId={last.id}
                        version={last.finishedAt ?? last.state}
                    />
                    {last.failureSummary === null ||
                    last.failureSummary === undefined ? null : (
                        <div role="alert">
                            <strong>{last.failureCode ?? ""}</strong>
                            <pre style={{ whiteSpace: "pre-wrap" }}>
                                {last.failureSummary}
                            </pre>
                        </div>
                    )}
                </Section>
            )}
        </Section>
    );
}

/** The log of a deployment (PRD D2): the end of what the engine said, secrets shown by their names. Read when opened; it is gone after the retention days (PRD M3). */
function LogPanel(props: {
    readonly environmentId: string;
    readonly deploymentId: string;
    readonly version: string;
}): ReactNode {
    const t = useT();
    const date = useDate();
    const [open, setOpen] = useState(false);
    return (
        <div>
            <Button variant="outline" size="sm" onClick={() => setOpen(!open)}>
                {t(open ? "environments.log.hide" : "environments.log")}
            </Button>
            {open ? <LogText {...props} date={date} /> : null}
        </div>
    );
}

function LogText(props: {
    readonly environmentId: string;
    readonly deploymentId: string;
    readonly version: string;
    readonly date: (value: string | null | undefined) => string;
}): ReactNode {
    const t = useT();
    const client = useAppClient();
    const { result, reload } = useResource(
        (signal) =>
            client.get(
                "/api/v1/environments/{environmentId}/deployments/{deploymentId}/log",
                {
                    path: {
                        environmentId: props.environmentId,
                        deploymentId: props.deploymentId,
                    },
                    signal,
                },
            ),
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
        return (
            <p>
                {log.logTailClearedAt === null ||
                log.logTailClearedAt === undefined
                    ? t("environments.log.none")
                    : t("environments.log.cleared", {
                          date: props.date(log.logTailClearedAt),
                      })}
            </p>
        );
    }
    return (
        <pre
            aria-label={t("environments.log")}
            style={{
                whiteSpace: "pre-wrap",
                maxHeight: "24rem",
                overflow: "auto",
            }}
        >
            {log.logTail}
        </pre>
    );
}

/** The preview (PRD D9): the rendering the environment would get if it were deployed now, with the refs resolved again and every secret as a placeholder. It changes nothing. */
function PreviewPanel(props: {
    readonly id: string;
    readonly version: string;
}): ReactNode {
    const t = useT();
    const client = useAppClient();
    const { result, reload } = useResource(
        (signal) =>
            client.get("/api/v1/environments/{environmentId}/preview", {
                path: { environmentId: props.id },
                signal,
            }),
        [client, props.id, props.version],
    );
    if (result.state === "loading") {
        return <Spinner label={t("shell.loading")} />;
    }
    if (result.state === "failed") {
        return <ProblemAlert problem={result.problem} onRetry={reload} />;
    }
    const preview = result.value;
    return (
        <Section title={t("environments.preview.title")}>
            <p>{t("environments.preview.note")}</p>
            <Button variant="outline" size="sm" onClick={reload}>
                {t("environments.reload")}
            </Button>
            <ul aria-label={t("environments.refs")}>
                {preview.slots.map((slot) => (
                    <li
                        key={slot.component}
                    >{`${slot.component}: ${slot.pullRequestNumber === null || slot.pullRequestNumber === undefined ? slot.branch : `#${String(slot.pullRequestNumber)} (${slot.branch})`} @ ${slot.commit.slice(0, 12)}`}</li>
                ))}
            </ul>
            <pre
                aria-label={t("environments.preview.compose")}
                style={{ whiteSpace: "pre-wrap" }}
            >
                {preview.compose}
            </pre>
        </Section>
    );
}

/** Redeploy (PRD L5): another deployment of a running environment, with the refs of the last one resolved again, or with other ones chosen here (a branch, or a pull request that follows or is pinned). */
function RedeployForm(props: {
    readonly environment: { readonly id: string; readonly version: string };
    readonly slots: readonly {
        readonly component: string;
        readonly projectId: string;
        readonly branch: string;
        readonly pullRequestId?: string | null;
        readonly pinned: boolean;
    }[];
    readonly onDone: () => void;
}): ReactNode {
    const t = useT();
    const client = useAppClient();
    const change = useChange();
    const [choices, setChoices] = useState<Readonly<Record<string, Choice>>>(
        {},
    );
    const choiceOf = (component: string): Choice =>
        choices[component] ?? defaultChoice;
    return (
        <Section title={t("environments.redeploy.title")}>
            <form
                noValidate
                onSubmit={(event) => {
                    event.preventDefault();
                    void change
                        .run(
                            () =>
                                client.post(
                                    "/api/v1/environments/{environmentId}/redeploy",
                                    {
                                        path: {
                                            environmentId: props.environment.id,
                                        },
                                        headers: {
                                            "If-Match": ifMatch(
                                                props.environment,
                                            ),
                                        },
                                        body: {
                                            components: componentsOf(
                                                props.slots.map(
                                                    (slot) =>
                                                        [
                                                            slot.component,
                                                            choiceOf(
                                                                slot.component,
                                                            ),
                                                        ] as const,
                                                ),
                                            ),
                                        },
                                    },
                                ),
                            { success: t("environments.deployed") },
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
                            defaultLabel={t("environments.keepRef", {
                                branch: slot.branch,
                            })}
                            current={{
                                pullRequestId: slot.pullRequestId,
                                pinned: slot.pinned,
                            }}
                            choice={choiceOf(slot.component)}
                            onChange={(choice) => {
                                setChoices((all) => ({
                                    ...all,
                                    [slot.component]: {
                                        ...(all[slot.component] ??
                                            defaultChoice),
                                        ...choice,
                                    },
                                }));
                            }}
                        />
                    ))}
                    {change.problem === undefined ? null : (
                        <ProblemAlert problem={change.problem} />
                    )}
                    <Button
                        type="submit"
                        disabled={
                            change.pending ||
                            props.slots.some((slot) =>
                                hasBlankBranch(choiceOf(slot.component)),
                            )
                        }
                    >
                        {t(
                            change.pending
                                ? "environments.deploying"
                                : "environments.deploy",
                        )}
                    </Button>
                </Stack>
            </form>
        </Section>
    );
}
