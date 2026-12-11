// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { ApiError } from "@eolent/api-client";
import { Providers, fakeClient, stubDialogs } from "../../test-support.tsx";
import { PullRequestsPage } from "./pullrequests.tsx";
import { sourcesMessages } from "./index.ts";

afterEach(cleanup);
stubDialogs();

const project = { id: "p1", name: "alpha" };
const pullRequest = {
  id: "r1",
  projectId: "p1",
  number: 7,
  title: "Fix the parser",
  authorName: "Ada",
  sourceBranch: "feature/x",
  targetBranch: "main",
  headCommit: "abc123",
  isFromFork: true,
  state: "open",
  webUrl: "https://host.example/pr/7",
  openedAt: "2026-11-26T10:00:00Z",
  updatedAtHost: "2026-11-27T10:00:00Z",
  closedAt: null,
};
const page = { items: [pullRequest], nextCursor: null };
const answers = {
  "GET /api/v1/projects": () => ({ items: [project], nextCursor: null }),
  "GET /api/v1/pull-requests": () => page,
};

function show(client: ReturnType<typeof fakeClient>["client"], permissions: readonly string[]) {
  render(
    <Providers client={client} permissions={permissions} messages={sourcesMessages.en}>
      <PullRequestsPage />
    </Providers>,
  );
}

const lastList = (calls: ReturnType<typeof fakeClient>["calls"]) => calls.filter((c) => c.path === "/api/v1/pull-requests").at(-1);

describe("the Pull requests screen", () => {
  it("lists the open pull requests with their project, branches and fork flag", async () => {
    const { client, calls } = fakeClient(answers);
    show(client, ["Sources.PullRequests.Read"]);
    expect(await screen.findByRole("link", { name: "#7" })).toBeTruthy();
    expect(screen.getByText("Fix the parser")).toBeTruthy();
    expect(screen.getByText("feature/x → main")).toBeTruthy();
    expect(screen.getByText("From a fork")).toBeTruthy();
    expect(lastList(calls)?.options?.filter).toEqual({ state: "open" });
  });

  it("asks for every state, or for one project, when the filters change", async () => {
    const { client, calls } = fakeClient(answers);
    show(client, ["Sources.PullRequests.Read"]);
    await screen.findByRole("link", { name: "#7" });
    fireEvent.change(screen.getByRole("combobox", { name: "State" }), { target: { value: "all" } });
    await waitFor(() => expect(lastList(calls)?.options?.filter).toEqual({ state: "open,merged,declined,gone" }));
    await screen.findByRole("option", { name: "alpha" });
    fireEvent.change(screen.getByRole("combobox", { name: "Project" }), { target: { value: "p1" } });
    await waitFor(() => expect(lastList(calls)?.options?.filter).toEqual({ state: "open,merged,declined,gone", projectId: "p1" }));
  });

  it("sends the search text as q, trimmed, and nothing when it is blank", async () => {
    const { client, calls } = fakeClient(answers);
    show(client, ["Sources.PullRequests.Read"]);
    await screen.findByRole("link", { name: "#7" });
    fireEvent.change(screen.getByLabelText(/^Search/), { target: { value: "  parser " } });
    fireEvent.click(screen.getByRole("button", { name: "Search" }));
    await waitFor(() => expect((lastList(calls)?.options?.query as { q?: string }).q).toBe("parser"));
    fireEvent.change(screen.getByLabelText(/^Search/), { target: { value: "   " } });
    fireEvent.click(screen.getByRole("button", { name: "Search" }));
    await waitFor(() => expect((lastList(calls)?.options?.query as { q?: string }).q).toBeUndefined());
  });

  it("says so when there is nothing to show", async () => {
    const { client } = fakeClient({ ...answers, "GET /api/v1/pull-requests": () => ({ items: [], nextCursor: null }) });
    show(client, ["Sources.PullRequests.Read"]);
    expect(await screen.findByText("There are no pull requests for this choice.")).toBeTruthy();
  });

  it("offers no refresh without the permission, nor before a project is chosen", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Sources.PullRequests.Read"]);
    await screen.findByRole("option", { name: "alpha" });
    fireEvent.change(screen.getByRole("combobox", { name: "Project" }), { target: { value: "p1" } });
    expect(screen.queryByRole("button", { name: "Refresh now" })).toBeNull();
  });

  it("refreshes the chosen project and reloads the list", async () => {
    const { client, calls } = fakeClient({
      ...answers,
      "POST /api/v1/projects/{projectId}/refresh": () => ({ projectsPolled: 1, projectsFailed: 0, projectsSkipped: 0, projectsLeft: 0, failure: null, created: 2, updated: 1, closed: 0 }),
    });
    show(client, ["Sources.PullRequests.Read", "Sources.PullRequests.Refresh"]);
    await screen.findByRole("option", { name: "alpha" });
    expect(screen.queryByRole("button", { name: "Refresh now" })).toBeNull();
    fireEvent.change(screen.getByRole("combobox", { name: "Project" }), { target: { value: "p1" } });
    const before = calls.filter((c) => c.path === "/api/v1/pull-requests").length;
    fireEvent.click(await screen.findByRole("button", { name: "Refresh now" }));
    expect(await screen.findByText("Refreshed: 2 new, 1 changed, 0 closed.")).toBeTruthy();
    expect(calls.find((c) => c.method === "POST")?.options?.path).toEqual({ projectId: "p1" });
    await waitFor(() => expect(calls.filter((c) => c.path === "/api/v1/pull-requests").length).toBeGreaterThan(before));
  });

  it("shows the refusal when the host was polled a moment ago", async () => {
    const refused = new ApiError({
      type: "urn:eolent:error:Sources.Refresh.TooSoon",
      title: "Polled a moment ago",
      status: 429,
      code: "Sources.Refresh.TooSoon",
      traceId: "t1",
      detail: "Try again in a few seconds.",
    });
    const { client } = fakeClient({
      ...answers,
      "POST /api/v1/projects/{projectId}/refresh": () => {
        throw refused;
      },
    });
    show(client, ["Sources.PullRequests.Read", "Sources.PullRequests.Refresh"]);
    await screen.findByRole("option", { name: "alpha" });
    fireEvent.change(screen.getByRole("combobox", { name: "Project" }), { target: { value: "p1" } });
    fireEvent.click(await screen.findByRole("button", { name: "Refresh now" }));
    expect((await screen.findAllByText(/Polled a moment ago|Try again in a few seconds/)).length).toBeGreaterThan(0);
  });

  it("opens the detail of a pull request with its link to the host", async () => {
    const { client } = fakeClient({ ...answers, "GET /api/v1/pull-requests/{pullRequestId}": () => ({ ...pullRequest, firstSeenAt: "", lastSeenAt: "", version: "v1" }) });
    show(client, ["Sources.PullRequests.Read"]);
    fireEvent.click(await screen.findByRole("link", { name: "#7" }));
    const link = await screen.findByRole("link", { name: "Open at the host" });
    expect(link.getAttribute("href")).toBe("https://host.example/pr/7");
    expect(link.getAttribute("rel")).toContain("noopener");
    expect(screen.getByText("abc123")).toBeTruthy();
  });
});
