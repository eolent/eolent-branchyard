// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { Providers, fakeClient, stubDialogs } from "../../test-support.tsx";
import { CodeHostsPage } from "./codehosts.tsx";
import { sourcesMessages } from "./index.ts";

afterEach(cleanup);
stubDialogs();

const host = {
  id: "s1",
  kind: "bitbucketServer",
  name: "Main code host",
  baseUrl: "https://code.example.test",
  authScheme: "basic",
  username: "robot",
  serverVersion: "4.4.1",
  hasCredential: true,
  credentialSetAt: "2026-12-10T10:00:00Z",
  status: "active",
  lastPolledAt: "2026-12-15T10:00:00Z",
  lastPollStatus: "ok",
  lastPollError: null,
  consecutiveFailures: 0,
  version: "v5",
  createdAt: "2026-12-01T10:00:00Z",
  updatedAt: "2026-12-10T10:00:00Z",
};
const project = { id: "p1", sourceId: "s1", hostKey: "SHOP", repoKey: "web", name: "web", isFollowed: false, status: "active", version: "v2" };
const answers = {
  "GET /api/v1/sources": () => ({ items: [host], nextCursor: null }),
  "GET /api/v1/sources/{sourceId}": () => host,
  "GET /api/v1/projects": () => ({ items: [project], nextCursor: null }),
  "GET /api/v1/sources/{sourceId}/repositories": () => ({
    items: [
      { hostKey: "SHOP", repoKey: "web", name: "web", defaultBranch: "main", cloneUrl: "https://code.example.test/scm/shop/web.git", webUrl: null },
      { hostKey: "SHOP", repoKey: "api", name: "api", defaultBranch: "main", cloneUrl: "https://code.example.test/scm/shop/api.git", webUrl: null },
      { hostKey: "SHOP", repoKey: "bare", name: "bare", defaultBranch: null, cloneUrl: null, webUrl: null },
    ],
    nextStart: null,
  }),
};
const all = [
  "Sources.CodeHosts.Read",
  "Sources.CodeHosts.Create",
  "Sources.CodeHosts.Update",
  "Sources.CodeHosts.Deactivate",
  "Sources.CodeHosts.TestConnection",
  "Sources.PullRequests.Refresh",
  "Sources.Projects.Read",
  "Sources.Projects.Create",
  "Sources.Projects.Update",
  "Sources.Projects.Deactivate",
  "Sources.Projects.Discover",
];

function show(client: ReturnType<typeof fakeClient>["client"], permissions: readonly string[]) {
  render(
    <Providers client={client} permissions={permissions} messages={sourcesMessages.en}>
      <CodeHostsPage />
    </Providers>,
  );
}

const open = async () => fireEvent.click(await screen.findByRole("link", { name: "Main code host" }));

describe("the Code hosts screen", () => {
  it("lists the hosts and shows one with its state and its projects", async () => {
    const { client } = fakeClient(answers);
    show(client, all);
    await open();
    expect(await screen.findByText("robot")).toBeTruthy();
    expect(await screen.findByText("web (Not followed)", { exact: false })).toBeTruthy();
  });

  it("connects a code host with its credential and sends no kind or scheme", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/sources": () => host });
    show(client, all);
    fireEvent.click(await screen.findByRole("button", { name: "Connect a code host" }));
    fireEvent.change(await screen.findByLabelText("Name"), { target: { value: " Main code host " } });
    fireEvent.change(screen.getByRole("textbox", { name: "Address" }), { target: { value: "https://code.example.test" } });
    fireEvent.change(screen.getByLabelText("User name"), { target: { value: "robot" } });
    fireEvent.change(screen.getByLabelText("Password or token"), { target: { value: "test-secret" } });
    fireEvent.click(screen.getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.options?.body).toEqual({ kind: null, name: "Main code host", baseUrl: "https://code.example.test", authScheme: null, username: "robot", password: "test-secret" });
  });

  it("tests the connection and says what the host answered", async () => {
    const { client } = fakeClient({ ...answers, "POST /api/v1/sources/{sourceId}/test-connection": () => ({ success: false, serverVersion: null, errorCode: "Sources.Host.Unauthorized" }) });
    show(client, all);
    await open();
    fireEvent.click(await screen.findByRole("button", { name: "Test the connection" }));
    expect(await screen.findByText("The connection failed: Sources.Host.Unauthorized.")).toBeTruthy();
  });

  it("changes only what was typed, says that a new address clears the credential, and sends the version", async () => {
    const { client, calls } = fakeClient({ ...answers, "PATCH /api/v1/sources/{sourceId}": () => host });
    show(client, all);
    await open();
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    fireEvent.change(await screen.findByRole("textbox", { name: "Address" }), { target: { value: "https://other.example.test" } });
    expect(screen.getByText("Changing the address or the user name clears the credential.")).toBeTruthy(); // the help of the password field
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PATCH" && c.path === "/api/v1/sources/{sourceId}")).toBe(true));
    const patch = calls.find((c) => c.method === "PATCH");
    expect(patch?.options?.body).toEqual({ baseUrl: "https://other.example.test" });
    expect((patch?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v5"');
  });

  it("reads the projects again after a poll", async () => {
    let polled = false;
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/sources/{sourceId}/refresh": () => { polled = true; return { projectsPolled: 1, projectsFailed: 0, created: 0, updated: 0 }; } });
    show(client, all);
    await open();
    await screen.findByText("web (Not followed)", { exact: false });
    const before = calls.filter((c) => c.path === "/api/v1/projects").length;
    fireEvent.click(await screen.findByRole("button", { name: "Poll now" }));
    await waitFor(() => expect(polled).toBe(true));
    await waitFor(() => expect(calls.filter((c) => c.path === "/api/v1/projects").length).toBeGreaterThan(before));
  });

  it("follows a project and adds a repository the host offers, but not one that has no clone address", async () => {
    const { client, calls } = fakeClient({ ...answers, "PATCH /api/v1/projects/{projectId}": () => project, "POST /api/v1/projects": () => project });
    show(client, all);
    await open();
    fireEvent.click(await screen.findByRole("button", { name: "Follow" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PATCH")).toBe(true));
    expect(calls.find((c) => c.method === "PATCH")?.options?.body).toEqual({ isFollowed: true });
    fireEvent.click(await screen.findByRole("button", { name: "Show the repositories of the host" }));
    expect(await screen.findByText("No clone address")).toBeTruthy();
    expect(screen.getByText("Added")).toBeTruthy(); // web is a project already
    fireEvent.click(screen.getByRole("button", { name: "Add" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.options?.body).toMatchObject({ sourceId: "s1", hostKey: "SHOP", repoKey: "api", cloneUrl: "https://code.example.test/scm/shop/api.git", isFollowed: true });
  });

  it("shows no button that changes anything to a person who may only read", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Sources.CodeHosts.Read", "Sources.Projects.Read"]);
    expect(screen.queryByRole("button", { name: "Connect a code host" })).toBeNull();
    await open();
    await screen.findByText("robot");
    for (const name of ["Test the connection", "Poll now", "Switch polling off", "Edit", "Follow", "Show the repositories of the host"]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
  });

  it("reads every page of the projects, so a repository on a later page is marked Added", async () => {
    const later = { ...project, id: "p2", repoKey: "api", name: "api" };
    const { client } = fakeClient({
      ...answers,
      "GET /api/v1/projects": (options: Record<string, unknown> | undefined) => ((options?.query as { cursor?: string } | undefined)?.cursor === undefined ? { items: [project], nextCursor: "c2" } : { items: [later], nextCursor: null }),
    });
    show(client, all);
    await open();
    fireEvent.click(await screen.findByRole("button", { name: "Show the repositories of the host" }));
    await screen.findByText("No clone address");
    expect(screen.getAllByText("Added")).toHaveLength(2); // web on the first page, api on the second
    expect(screen.queryByRole("button", { name: "Add" })).toBeNull();
  });

  it("renames a project with the version of the record", async () => {
    const { client, calls } = fakeClient({ ...answers, "PATCH /api/v1/projects/{projectId}": () => project });
    show(client, all);
    await open();
    fireEvent.click(await screen.findByRole("button", { name: "Rename" }));
    fireEvent.change(await screen.findByRole("textbox", { name: "Name of the project" }), { target: { value: " web shop " } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PATCH")).toBe(true));
    const patch = calls.find((c) => c.method === "PATCH");
    expect(patch?.options?.body).toEqual({ name: "web shop" });
    expect((patch?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v2"');
  });

  it("deactivates a project after asking, and offers only Reactivate on a deactivated one", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/projects/{projectId}/deactivate": () => project });
    show(client, all);
    await open();
    fireEvent.click(await screen.findByRole("button", { name: "Deactivate" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.path).toBe("/api/v1/projects/{projectId}/deactivate");
    cleanup();

    const off = fakeClient({ ...answers, "GET /api/v1/projects": () => ({ items: [{ ...project, status: "deactivated" }], nextCursor: null }) });
    show(off.client, all);
    await open();
    expect(await screen.findByText("web (Deactivated)", { exact: false })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Reactivate" })).toBeTruthy();
    for (const name of ["Follow", "Rename", "Deactivate"]) expect(screen.queryByRole("button", { name })).toBeNull();
  });

  it("offers no Rename or Deactivate to a person who may only read", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Sources.CodeHosts.Read", "Sources.Projects.Read"]);
    await open();
    await screen.findByText("web (Not followed)", { exact: false });
    for (const name of ["Rename", "Deactivate", "Follow"]) expect(screen.queryByRole("button", { name })).toBeNull();
  });
});
