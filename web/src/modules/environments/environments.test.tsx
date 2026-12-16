// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { Providers, fakeClient, stubDialogs } from "../../test-support.tsx";
import { EngineReportPage, EnvironmentsPage } from "./environments.tsx";
import { environmentsMessages } from "./index.ts";

afterEach(cleanup);
stubDialogs();

const deployment = {
  id: "d1",
  sequence: 1,
  reason: "create",
  state: "failed",
  requestedAt: "2026-12-14T10:00:00Z",
  startedAt: "2026-12-14T10:00:30Z",
  finishedAt: "2026-12-14T10:02:00Z",
  failureCode: "Environments.Engine.DeployFailed",
  failureSummary: "The build or the start failed: exit code 1",
  slots: [
    { component: "api", refKind: "defaultBranch", projectKey: "ACME/shop-api", projectId: "p-api", pinned: false, branch: "main", commit: "a".repeat(40), pullRequestId: null, pullRequestNumber: null, pullRequestTitle: null },
    { component: "web", refKind: "pullRequest", projectKey: "ACME/shop-web", projectId: "p-web", pinned: false, branch: "feature/cart", commit: "c".repeat(40), pullRequestId: "pr1", pullRequestNumber: 42, pullRequestTitle: "New cart" },
  ],
};
const environment = {
  id: "e1",
  name: "Cart review",
  hostName: "shopa",
  templateId: "t1",
  templateName: "web-shop",
  templateVersionId: "v1",
  templateVersionNumber: 3,
  ownerSubject: "u1",
  wantedState: "running",
  observedState: "failed",
  observedAt: null,
  observationNote: null,
  followNotice: null,
  destroyedAt: null,
  expiresAt: "2026-12-17T10:00:00Z",
  workdaysLeft: 3,
  keptAt: null,
  keptBy: null,
  keptReason: null,
  destroyAt: null,
  queuePosition: null,
  lastDeployment: deployment,
  links: [{ component: "web", url: "https://web-shopa.preview.example.test" }],
  version: "v7",
  createdAt: "2026-12-14T10:00:00Z",
  updatedAt: "2026-12-14T10:02:00Z",
};
const option = {
  templateId: "t1",
  templateName: "web-shop",
  versionId: "v1",
  versionNumber: 3,
  freeHostNames: ["shopa", "shopb"],
  components: [
    { name: "api", kind: "build", projectId: "p-api", projectKey: "ACME/shop-api", defaultBranch: "main", isExposed: true },
    { name: "web", kind: "build", projectId: "p-web", projectKey: "ACME/shop-web", defaultBranch: "main", isExposed: true },
    { name: "cache", kind: "image", projectId: null, projectKey: null, defaultBranch: null, isExposed: false },
  ],
};
const pullRequest = { id: "pr1", projectId: "p-web", number: 42, title: "New cart", sourceBranch: "feature/cart", isFromFork: false };
const forked = { id: "pr2", projectId: "p-web", number: 43, title: "From a fork", sourceBranch: "x", isFromFork: true };
const answers = {
  "GET /api/v1/environments": () => ({ items: [environment], nextCursor: null }),
  "GET /api/v1/environments/{environmentId}": () => environment,
  "GET /api/v1/environment-options": () => ({ items: [option] }),
  "GET /api/v1/pull-requests": (options: Record<string, unknown> | undefined) =>
    (options?.filter as { projectId?: string } | undefined)?.projectId === "p-web" ? { items: [pullRequest, forked], nextCursor: null } : { items: [], nextCursor: null },
};
const all = ["Environments.Environments.Read", "Environments.Environments.Create", "Environments.Environments.ChangeOwn", "Environments.Preview.Read"];

function show(client: ReturnType<typeof fakeClient>["client"], permissions: readonly string[]) {
  render(
    <Providers client={client} permissions={permissions} messages={environmentsMessages.en}>
      <EnvironmentsPage />
    </Providers>,
  );
}

describe("the Environments screen", () => {
  it("lists the environments with their host name, template version and state", async () => {
    const { client } = fakeClient(answers);
    show(client, all);
    expect(await screen.findByRole("link", { name: "Cart review" })).toBeTruthy();
    expect(screen.getByText("web-shop v3")).toBeTruthy();
    expect(screen.getByText("Failed")).toBeTruthy();
  });

  it("shows in the list when an environment stops, and says No expiry for a kept one", async () => {
    const running = { ...environment, wantedState: "running", observedState: "running" };
    const kept = { ...running, id: "e2", name: "Kept review", keptAt: "2026-12-10T10:00:00Z", keptReason: "demo", expiresAt: null, workdaysLeft: null };
    const { client } = fakeClient({ ...answers, "GET /api/v1/environments": () => ({ items: [running, kept], nextCursor: null }) });
    show(client, all);
    await screen.findByRole("link", { name: "Kept review" });
    expect(screen.getByText("No expiry")).toBeTruthy();
    expect(screen.getByText("3 workday(s) left", { exact: false })).toBeTruthy();
  });

  it("offers no New environment without the permission", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Environments.Environments.Read"]);
    await screen.findByRole("link", { name: "Cart review" });
    expect(screen.queryByRole("button", { name: "New environment" })).toBeNull();
  });

  it("deploys a template version with a pull request for one component and a typed branch for another", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/environments": () => environment });
    show(client, all);
    fireEvent.click(await screen.findByRole("button", { name: "New environment" }));
    fireEvent.change(await screen.findByLabelText("Name"), { target: { value: " Cart review " } });
    fireEvent.change(screen.getByRole("combobox", { name: "Host name" }), { target: { value: "shopb" } });
    await screen.findByRole("option", { name: "#42 New cart (feature/cart)" });
    expect(screen.queryByRole("option", { name: /From a fork/ })).toBeNull();
    expect(screen.queryByRole("combobox", { name: "Branch of cache" })).toBeNull();
    fireEvent.change(screen.getByRole("combobox", { name: "Branch of web" }), { target: { value: "pr:pr1" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "Keep this commit (do not follow the pull request)" }));
    fireEvent.change(screen.getByRole("combobox", { name: "Branch of api" }), { target: { value: "branch" } });
    fireEvent.change(screen.getByLabelText("Branch name of api"), { target: { value: "feature/x " } });
    fireEvent.click(screen.getByRole("button", { name: "Deploy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const post = calls.find((c) => c.method === "POST");
    expect(post?.options?.body).toEqual({
      name: "Cart review",
      templateVersionId: "v1",
      hostName: "shopb",
      components: [
        { component: "api", pullRequestId: null, branch: "feature/x", pinned: null },
        { component: "web", pullRequestId: "pr1", branch: null, pinned: true },
      ],
    });
    expect((post?.options?.headers as Record<string, string>)["Idempotency-Key"]).toBeTruthy();
  });

  it("shows the last deployment with its refs and its error text, and destroys after a confirmation", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/environments/{environmentId}/destroy": () => ({ ...environment, wantedState: "destroyed" }) });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    expect(await screen.findByText("The build or the start failed: exit code 1")).toBeTruthy();
    expect(screen.getByText(`web: #42 (feature/cart) @ ${"c".repeat(12)}`)).toBeTruthy();
    expect(screen.getByRole("link", { name: "web: https://web-shopa.preview.example.test" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Destroy" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Destroy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const post = calls.find((c) => c.method === "POST");
    expect(post?.options?.path).toEqual({ environmentId: "e1" });
    expect((post?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v7"');
  });

  it("stops a running environment and extends it by the chosen workdays", async () => {
    const { client, calls } = fakeClient({
      ...answers,
      "POST /api/v1/environments/{environmentId}/stop": () => ({ ...environment, wantedState: "stopped" }),
      "POST /api/v1/environments/{environmentId}/extend": () => environment,
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    expect(await screen.findByText(/3 workday\(s\) left/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Start" })).toBeNull();

    fireEvent.change(screen.getByRole("combobox", { name: "Extend by" }), { target: { value: "5" } });
    fireEvent.click(screen.getByRole("button", { name: "Extend" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const extend = calls.find((c) => c.method === "POST");
    expect(extend?.path).toBe("/api/v1/environments/{environmentId}/extend");
    expect(extend?.options?.body).toEqual({ workdays: 5 });
    expect((extend?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v7"');

    fireEvent.click(screen.getByRole("button", { name: "Stop" }));
    await waitFor(() => expect(calls.filter((c) => c.method === "POST")).toHaveLength(2));
    expect(calls.filter((c) => c.method === "POST")[1]?.path).toBe("/api/v1/environments/{environmentId}/stop");
  });

  it("keeps an environment running with a reason, and only then", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/environments/{environmentId}/keep": () => environment });
    show(client, [...all, "Environments.Environments.Keep"]);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    const button = await screen.findByRole("button", { name: "Keep running" });
    expect((button as HTMLButtonElement).disabled).toBe(true);

    fireEvent.change(screen.getByRole("textbox", { name: /Reason to keep it running/ }), { target: { value: " The whole project " } });
    fireEvent.click(button);
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const keep = calls.find((c) => c.method === "POST");
    expect(keep?.path).toBe("/api/v1/environments/{environmentId}/keep");
    expect(keep?.options?.body).toEqual({ reason: "The whole project" });
    expect((keep?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v7"');
  });

  it("shows why a kept environment has no expiry, offers no Extend, and lets it expire again", async () => {
    const kept = { ...environment, expiresAt: null, workdaysLeft: null, keptAt: "2026-12-16T10:00:00Z", keptBy: "u1", keptReason: "The whole project" };
    const { client, calls } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}": () => kept,
      "POST /api/v1/environments/{environmentId}/release": () => environment,
    });
    show(client, [...all, "Environments.Environments.Keep"]);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    expect(await screen.findByText(/No expiry since .*: The whole project/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Extend" })).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Let it expire again" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.path).toBe("/api/v1/environments/{environmentId}/release");
  });

  it("creates a kept environment from the form when a reason is given", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/environments": () => environment });
    show(client, [...all, "Environments.Environments.Keep"]);
    fireEvent.click(await screen.findByRole("button", { name: "New environment" }));
    fireEvent.change(await screen.findByRole("textbox", { name: "Name" }), { target: { value: "Project" } });
    fireEvent.change(screen.getByRole("textbox", { name: /Keep running without an expiry/ }), { target: { value: "The whole project" } });
    fireEvent.click(screen.getByRole("button", { name: "Deploy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.options?.body).toMatchObject({ name: "Project", keepReason: "The whole project" });
  });

  it("offers to keep an environment only with the permission, in the form and in the record", async () => {
    const { client } = fakeClient(answers);
    show(client, all);
    fireEvent.click(await screen.findByRole("button", { name: "New environment" }));
    await screen.findByRole("textbox", { name: "Name" });
    expect(screen.queryByRole("textbox", { name: /Keep running without an expiry/ })).toBeNull();
    cleanup();

    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    await screen.findByRole("button", { name: "Extend" });
    expect(screen.queryByRole("button", { name: "Keep running" })).toBeNull();
  });

  it("starts a stopped environment and shows its place in the queue and when it will be destroyed", async () => {
    const stoppedEnvironment = { ...environment, wantedState: "stopped", observedState: "stopped", destroyAt: "2026-12-22T10:00:00Z", queuePosition: 2 };
    const { client, calls } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}": () => stoppedEnvironment,
      "POST /api/v1/environments/{environmentId}/start": () => stoppedEnvironment,
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    expect(await screen.findByText("Waiting for a free place, position 2")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Stop" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Extend" })).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Start" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.path).toBe("/api/v1/environments/{environmentId}/start");
  });

  it("previews with another branch for one component, without deploying, and goes back to the preview of now", async () => {
    const { client, calls } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}/preview": () => ({ compose: "services:\n  now: {}", digest: "d".repeat(64), slots: deployment.slots }),
      "POST /api/v1/environments/{environmentId}/preview": () => ({ compose: "services:\n  other: {}", digest: "e".repeat(64), slots: deployment.slots }),
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Preview" }));
    expect((await screen.findByLabelText("Rendered Compose file")).textContent).toContain("now");

    fireEvent.click(screen.getByRole("button", { name: "Preview with other refs" }));
    fireEvent.change(await screen.findByRole("combobox", { name: "Branch of api" }), { target: { value: "branch" } });
    fireEvent.change(screen.getByLabelText("Branch name of api"), { target: { value: "feature/y" } });
    fireEvent.click(screen.getByRole("button", { name: "Show the preview" }));
    await waitFor(() => expect((screen.getByLabelText("Rendered Compose file").textContent ?? "").includes("other")).toBe(true));
    const post = calls.find((c) => c.method === "POST");
    expect(post?.path).toBe("/api/v1/environments/{environmentId}/preview");
    expect(post?.options?.body).toEqual({ components: [{ component: "api", pullRequestId: null, branch: "feature/y", pinned: null }] });
    expect(calls.filter((c) => c.method === "POST")).toHaveLength(1); // nothing was deployed

    fireEvent.click(screen.getByRole("button", { name: "Preview of now" }));
    await waitFor(() => expect((screen.getByLabelText("Rendered Compose file").textContent ?? "").includes("now")).toBe(true));

    // Closing the preview and opening it again never brings back the refs chosen before.
    fireEvent.click(screen.getByRole("button", { name: "Preview with other refs" }));
    fireEvent.change(await screen.findByRole("combobox", { name: "Branch of api" }), { target: { value: "branch" } });
    fireEvent.change(screen.getByLabelText("Branch name of api"), { target: { value: "feature/z" } });
    fireEvent.click(screen.getByRole("button", { name: "Show the preview" }));
    await waitFor(() => expect((screen.getByLabelText("Rendered Compose file").textContent ?? "").includes("other")).toBe(true));
    fireEvent.click(screen.getByRole("button", { name: "Hide the preview" }));
    fireEvent.click(screen.getByRole("button", { name: "Preview" }));
    await waitFor(() => expect((screen.getByLabelText("Rendered Compose file").textContent ?? "").includes("now")).toBe(true));
  });

  it("offers the preview with other refs only to a person who may change the environment", async () => {
    const { client } = fakeClient({ ...answers, "GET /api/v1/environments/{environmentId}/preview": () => ({ compose: "services:\n  now: {}", digest: "d".repeat(64), slots: deployment.slots }) });
    show(client, ["Environments.Environments.Read", "Environments.Preview.Read"]);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Preview" }));
    await screen.findByLabelText("Rendered Compose file");
    expect(screen.queryByRole("button", { name: "Preview with other refs" })).toBeNull();
  });

  it("starts a stopped environment with another branch for one component", async () => {
    const stoppedEnvironment = { ...environment, wantedState: "stopped", observedState: "stopped", queuePosition: null };
    const { client, calls } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}": () => stoppedEnvironment,
      "POST /api/v1/environments/{environmentId}/start": () => stoppedEnvironment,
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Start with other refs" }));
    expect(await screen.findByText("Start with these refs")).toBeTruthy();
    fireEvent.change(await screen.findByRole("combobox", { name: "Branch of api" }), { target: { value: "branch" } });
    fireEvent.change(screen.getByLabelText("Branch name of api"), { target: { value: "feature/y" } });
    fireEvent.click(screen.getByRole("button", { name: "Deploy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const post = calls.find((c) => c.method === "POST");
    expect(post?.path).toBe("/api/v1/environments/{environmentId}/start");
    expect(post?.options?.body).toEqual({ components: [{ component: "api", pullRequestId: null, branch: "feature/y", pinned: null }] });
  });

  it("shows that a followed pull request is no longer followed", async () => {
    const { client } = fakeClient({ ...answers, "GET /api/v1/environments/{environmentId}": () => ({ ...environment, followNotice: "web: merged" }) });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    expect(await screen.findByText("No longer followed: web: merged. The environment keeps the last commit it had.")).toBeTruthy();
  });

  it("shows the preview only to a person who may read it, with the rendering and the refs", async () => {
    const { client, calls } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}/preview": () => ({ compose: "services:\n  web: {}", digest: "d".repeat(64), slots: deployment.slots }),
    });
    show(client, ["Environments.Environments.Read"]);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    await screen.findByText("web-shop v3");
    expect(screen.queryByRole("button", { name: "Preview" })).toBeNull();
    cleanup();

    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Preview" }));
    expect(await screen.findByLabelText("Rendered Compose file")).toBeTruthy();
    expect(screen.getAllByText(`web: #42 (feature/cart) @ ${"c".repeat(12)}`).length).toBeGreaterThan(0);
    expect(calls.some((c) => c.path === "/api/v1/environments/{environmentId}/preview")).toBe(true);
  });

  it("shows the log of the last deployment when opened, and says when it was cleared", async () => {
    let answer: { logTail: string | null; logTailClearedAt: string | null } = { logTail: "== Deploy Stack ==\nall services up", logTailClearedAt: null };
    const { client, calls } = fakeClient({ ...answers, "GET /api/v1/environments/{environmentId}/deployments/{deploymentId}/log": () => answer });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    await screen.findByText("web-shop v3");
    expect(calls.some((c) => c.path.endsWith("/log"))).toBe(false); // read only when opened
    fireEvent.click(await screen.findByRole("button", { name: "Log of this deployment" }));
    expect((await screen.findByLabelText("Log of this deployment")).textContent).toContain("all services up");
    expect(calls.find((c) => c.path.endsWith("/log"))?.options?.path).toEqual({ environmentId: "e1", deploymentId: "d1" });
    cleanup();

    answer = { logTail: null, logTailClearedAt: "2026-12-22T05:00:00Z" };
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Log of this deployment" }));
    expect(await screen.findByText(/The log was cleared on/)).toBeTruthy();
  });

  it("redeploys with the last refs resolved again, and with a pull request chosen and followed", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/environments/{environmentId}/redeploy": () => environment });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Redeploy" }));
    expect(await screen.findByText("Redeploy with these refs")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Deploy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const first = calls.find((c) => c.method === "POST");
    expect(first?.path).toBe("/api/v1/environments/{environmentId}/redeploy");
    expect(first?.options?.body).toEqual({ components: [] }); // nothing named: every ref is kept and resolved again
    expect((first?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v7"');
  });

  it("redeploys with another branch for one component", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/environments/{environmentId}/redeploy": () => environment });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Redeploy" }));
    fireEvent.change(await screen.findByRole("combobox", { name: "Branch of api" }), { target: { value: "branch" } });
    expect((screen.getByRole("button", { name: "Deploy" }) as HTMLButtonElement).disabled).toBe(true); // a branch with no name is not sent
    fireEvent.change(screen.getByLabelText("Branch name of api"), { target: { value: "feature/y" } });
    expect((screen.getByRole("button", { name: "Deploy" }) as HTMLButtonElement).disabled).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Deploy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.options?.body).toEqual({ components: [{ component: "api", pullRequestId: null, branch: "feature/y", pinned: null }] });
  });

  it("keeps the pin of a slot that is pinned now when the same pull request is chosen again in a redeploy", async () => {
    const pinnedEnvironment = { ...environment, lastDeployment: { ...deployment, slots: deployment.slots.map((slot) => (slot.component === "web" ? { ...slot, pinned: true } : slot)) } };
    const { client, calls } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}": () => pinnedEnvironment,
      "POST /api/v1/environments/{environmentId}/redeploy": () => pinnedEnvironment,
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    fireEvent.click(await screen.findByRole("button", { name: "Redeploy" }));
    fireEvent.change(await screen.findByRole("combobox", { name: "Branch of web" }), { target: { value: "pr:pr1" } });
    expect((screen.getByRole("checkbox", { name: "Keep this commit (do not follow the pull request)" }) as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Deploy" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.options?.body).toEqual({ components: [{ component: "web", pullRequestId: "pr1", branch: null, pinned: true }] });
  });

  it("offers Stop, Extend, Redeploy and Destroy only to a person who may change the environment", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Environments.Environments.Read"]);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    await screen.findByText("web-shop v3");
    for (const name of ["Stop", "Extend", "Redeploy", "Destroy"]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
  });

  it("reads an environment that is being created again until it settles", async () => {
    let reads = 0;
    const creating = { ...environment, observedState: "creating", lastDeployment: { ...deployment, state: "building", failureCode: null, failureSummary: null, finishedAt: null } };
    const { client } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}": () => {
        reads += 1;
        return reads === 1 ? creating : { ...environment, observedState: "running", lastDeployment: { ...deployment, state: "succeeded", failureCode: null, failureSummary: null } };
      },
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    await screen.findByText("Creating");
    await waitFor(() => expect(reads).toBeGreaterThan(1), { timeout: 6000 });
    await waitFor(() => expect(screen.getAllByText("Running").length).toBeGreaterThan(0), { timeout: 6000 });
  }, 15000);

  it("does not read an environment again for ever when its destroy has failed", async () => {
    let reads = 0;
    const stuck = { ...environment, wantedState: "destroyed", observedState: "failed" };
    const { client } = fakeClient({
      ...answers,
      "GET /api/v1/environments/{environmentId}": () => {
        reads += 1;
        return stuck;
      },
    });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "Cart review" }));
    await screen.findAllByText("Failed");
    await new Promise((resolve) => setTimeout(resolve, 3600));
    expect(reads).toBe(1);
  }, 15000);

  it("shows the report on the engine: never made, then with both lists and a link to the environment", async () => {
    let report: { ranAt: string | null; engineError: string | null; onlyInEngine: { kind: string; name: string }[]; onlyInRecords: { kind: string; name: string; environmentId: string }[] } = { ranAt: null, engineError: null, onlyInEngine: [], onlyInRecords: [] };
    const { client } = fakeClient({ ...answers, "GET /api/v1/environment-engine-report": () => report });
    const showReport = () =>
      render(
        <Providers client={client} permissions={["Environments.EngineReport.Read"]} messages={environmentsMessages.en}>
          <EngineReportPage />
        </Providers>,
      );
    showReport();
    expect(await screen.findByText("The report has not been made yet. It is made once a day, on workdays.")).toBeTruthy();
    cleanup();

    report = { ranAt: "2026-12-15T05:00:00Z", engineError: null, onlyInEngine: [{ kind: "stack", name: "by-ghost" }], onlyInRecords: [{ kind: "clone", name: "by-shopa-web", environmentId: "e1" }] };
    showReport();
    expect(await screen.findByText("stack: by-ghost")).toBeTruthy();
    expect(screen.getByText(/clone: by-shopa-web/)).toBeTruthy();
    expect(screen.getByRole("link", { name: "Open the environment" }).getAttribute("href")).toContain("/environments/e1");
    cleanup();

    report = { ranAt: "2026-12-15T05:00:00Z", engineError: "Komodo did not answer", onlyInEngine: [], onlyInRecords: [] };
    showReport();
    expect(await screen.findByText("Komodo did not answer")).toBeTruthy();
    expect(screen.queryByText("Nothing.")).toBeNull(); // an unread engine is not a clean result
    expect(screen.getByText("The comparison did not run, so what the engine has and what is recorded is not known.")).toBeTruthy();
  });

  it("tests the engine connection and says what it answered, only to a person who may", async () => {
    let answer: { success: boolean; errorCode: string | null; disks: number } = { success: true, errorCode: null, disks: 2 };
    const { client, calls } = fakeClient({ ...answers, "GET /api/v1/environment-engine-report": () => ({ ranAt: null, engineError: null, onlyInEngine: [], onlyInRecords: [] }), "POST /api/v1/environment-engine/test-connection": () => answer });
    const showReport = (permissions: string[]) =>
      render(
        <Providers client={client} permissions={permissions} messages={environmentsMessages.en}>
          <EngineReportPage />
        </Providers>,
      );
    showReport(["Environments.EngineReport.Read"]);
    await screen.findByText("The report has not been made yet. It is made once a day, on workdays.");
    expect(screen.queryByRole("button", { name: "Test the engine connection" })).toBeNull();
    cleanup();

    showReport(["Environments.EngineReport.Read", "Environments.EngineReport.Test"]);
    fireEvent.click(await screen.findByRole("button", { name: "Test the engine connection" }));
    expect(await screen.findByText("The engine answered (2 disks reported).")).toBeTruthy();
    answer = { success: false, errorCode: "Environments.Engine.Unauthorised", disks: 0 };
    fireEvent.click(screen.getByRole("button", { name: "Test the engine connection" }));
    expect(await screen.findByText("The engine connection failed: Environments.Engine.Unauthorised.")).toBeTruthy();
    expect(calls.filter((c) => c.method === "POST")).toHaveLength(2);
  });

  it("shows the cleaning of the engine and warns when the data disk is over 80 percent full", async () => {
    let report: Record<string, unknown> = { ranAt: null, engineError: null, onlyInEngine: [], onlyInRecords: [], prunedAt: null, pruneError: null, disk: null, diskError: null };
    const { client } = fakeClient({ ...answers, "GET /api/v1/environment-engine-report": () => report });
    const showReport = () =>
      render(
        <Providers client={client} permissions={["Environments.EngineReport.Read"]} messages={environmentsMessages.en}>
          <EngineReportPage />
        </Providers>,
      );
    showReport();
    expect(await screen.findByText("Unused images and the build cache have not been removed yet.")).toBeTruthy();
    cleanup();

    report = { ...report, prunedAt: "2026-12-15T05:00:00Z", disk: { mount: "/", usedGb: 42.5, totalGb: 100, percent: 42.5, warning: false } };
    showReport();
    expect(await screen.findByText(/Data disk \/: 42\.5 % full \(43 of 100 GB\)\./)).toBeTruthy();
    expect(screen.queryByText(/Warning: the data disk/)).toBeNull();
    cleanup();

    report = { ...report, pruneError: "docker said no", disk: { mount: "/", usedGb: 91, totalGb: 100, percent: 91, warning: true } };
    showReport();
    expect(await screen.findByText(/Warning: the data disk \/ is 91 % full/)).toBeTruthy();
    expect(screen.getByText("docker said no")).toBeTruthy();
    cleanup();

    report = { ...report, pruneError: null, disk: null, diskError: "no stats" };
    showReport();
    expect(await screen.findByText("no stats")).toBeTruthy();
  });
});
