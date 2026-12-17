// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { Providers, fakeClient, stubDialogs } from "../../test-support.tsx";
import { TemplatesPage } from "./templates.tsx";
import { templatesMessages } from "./index.ts";

afterEach(cleanup);
stubDialogs();

const template = { id: "t1", name: "web-shop", description: "The shop", status: "active", hostNames: ["shopa", "shopb"], version: "v2", createdAt: "2026-12-10T10:00:00Z", updatedAt: "2026-12-10T10:00:00Z" };
const draft = { id: "v-draft", state: "draft", number: null, digest: null, errorCount: 1, version: "v1", createdAt: "2026-12-14T10:00:00Z", updatedAt: "2026-12-14T10:00:00Z", publishedAt: null, retiredAt: null };
const published = { id: "v1", state: "published", number: 1, digest: "d".repeat(64), errorCount: 0, version: "v3", createdAt: "2026-12-10T10:00:00Z", updatedAt: "2026-12-10T10:00:00Z", publishedAt: "2026-12-10T10:00:00Z", retiredAt: null };
const draftVersion = { ...draft, templateId: "t1", text: "components: {}", databaseEngine: null, databaseNamePattern: null, errors: [{ path: "components", code: "Empty", message: "A version needs a component." }], components: [] };
const publishedVersion = { ...published, templateId: "t1", text: "components:\n  web: {}", databaseEngine: null, databaseNamePattern: null, errors: [], components: [{ name: "web", kind: "build", projectKey: "shop/web" }] };
const answers = {
  "GET /api/v1/templates": () => ({ items: [template], nextCursor: null }),
  "GET /api/v1/templates/{templateId}": () => template,
  "GET /api/v1/templates/{templateId}/versions": () => ({ items: [draft, published] }),
  "GET /api/v1/template-versions/{versionId}": (options: Record<string, unknown> | undefined) => ((options?.path as { versionId?: string } | undefined)?.versionId === "v1" ? publishedVersion : draftVersion),
};
const all = ["Templates.Templates.Read", "Templates.Templates.Create", "Templates.Templates.Deactivate", "Templates.Templates.Update", "Templates.Versions.Edit", "Templates.Versions.Publish", "Templates.Versions.Retire"];

function show(client: ReturnType<typeof fakeClient>["client"], permissions: readonly string[]) {
  render(
    <Providers client={client} permissions={permissions} messages={templatesMessages.en}>
      <TemplatesPage />
    </Providers>,
  );
}

describe("the Templates screen", () => {
  it("lists the templates and shows one with its versions, the draft first", async () => {
    const { client } = fakeClient(answers);
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    expect(await screen.findByText("The shop")).toBeTruthy();
    expect(screen.getByText("shopa, shopb")).toBeTruthy();
    const rows = within(await screen.findByRole("table", { name: "Versions" })).getAllByRole("row");
    expect(rows[1]?.textContent).toContain("draftDraft1"); // the draft first: its state and its one error
    expect(rows[2]?.textContent).toContain("Version 1Published0");
    // A template that has a draft starts no second one.
    expect(screen.queryByRole("button", { name: "Start a draft" })).toBeNull();
  });

  it("creates a template with its host-name pool, one name per line", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/templates": () => template });
    show(client, all);
    fireEvent.click(await screen.findByRole("button", { name: "New template" }));
    fireEvent.change(await screen.findByLabelText("Name"), { target: { value: " web-shop " } });
    fireEvent.change(screen.getByLabelText("Host names (one per line)"), { target: { value: "ShopA\n\n shopb \n" } });
    fireEvent.click(screen.getByRole("button", { name: "Create the template" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.options?.body).toEqual({ name: "web-shop", description: null, hostNames: ["shopa", "shopb"] });
  });

  it("edits the text of the draft with the version of the record, and shows its errors", async () => {
    const { client, calls } = fakeClient({ ...answers, "PUT /api/v1/template-versions/{versionId}": () => draftVersion });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    await screen.findAllByRole("button", { name: "Open" });
    expect(await screen.findByText("components: A version needs a component.")).toBeTruthy();
    expect((screen.getByRole("button", { name: "Publish" }) as HTMLButtonElement).disabled).toBe(true); // a text with errors is not published
    fireEvent.click(await screen.findByRole("button", { name: "Expand" })); // the text is edited in the large dialog
    const dialog = await screen.findByRole("dialog");
    fireEvent.change(within(dialog).getByLabelText("Text of the version"), { target: { value: "components:\n  web: {}" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Done" }));
    fireEvent.click(screen.getByRole("button", { name: "Save the text" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PUT")).toBe(true));
    const put = calls.find((c) => c.method === "PUT");
    expect(put?.options?.body).toEqual({ text: "components:\n  web: {}" });
    expect((put?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v1"');
  });

  it("shows a published version as frozen and retires it after asking", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/template-versions/{versionId}/retire": () => publishedVersion });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    const open = await screen.findAllByRole("button", { name: "Open" });
    fireEvent.click(open[0] as HTMLElement);
    expect(await screen.findByText("A published or retired version cannot be changed.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Save the text" })).toBeNull();
    expect(screen.getByText("web (build) shop/web")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Retire" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Retire" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.path).toBe("/api/v1/template-versions/{versionId}/retire");
  });

  it("shows no buttons that change anything to a person who may only read", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Templates.Templates.Read"]);
    expect(screen.queryByRole("button", { name: "New template" })).toBeNull();
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    await screen.findByText("The shop");
    expect(screen.queryByRole("button", { name: "Deactivate" })).toBeNull();
    await screen.findAllByRole("button", { name: "Open" });
    await screen.findByLabelText("Text of the version");
    expect(screen.queryByRole("button", { name: "Save the text" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Discard the draft" })).toBeNull();
  });

  it("shows the text of the draft, else of the published version, without a click on Open", async () => {
    const { client } = fakeClient(answers);
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    expect(await screen.findByLabelText("Text of the version")).toBeTruthy();
  });

  it("opens the text of a published version in the dialog, read-only", async () => {
    const { client } = fakeClient({ ...answers, "GET /api/v1/templates/{templateId}/versions": () => ({ items: [published] }) });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    fireEvent.click(await screen.findByRole("button", { name: "Expand" }));
    const box = within(await screen.findByRole("dialog")).getByLabelText("Text of the version") as HTMLTextAreaElement;
    expect(box.readOnly).toBe(true);
  });

  it("shows Publish only with the right to publish and Retire only with the right to retire", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Templates.Templates.Read", "Templates.Versions.Edit"]);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    const open = await screen.findAllByRole("button", { name: "Open" });
    await screen.findByRole("button", { name: "Save the text" });
    expect(screen.queryByRole("button", { name: "Publish" })).toBeNull();
    fireEvent.click(open[0] as HTMLElement);
    await screen.findByText("A published or retired version cannot be changed.");
    expect(screen.queryByRole("button", { name: "Retire" })).toBeNull();
  });

  it("offers no new draft on a deactivated template", async () => {
    const { client } = fakeClient({ ...answers, "GET /api/v1/templates/{templateId}": () => ({ ...template, status: "inactive" }), "GET /api/v1/templates/{templateId}/versions": () => ({ items: [published] }) });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    await screen.findByRole("table", { name: "Versions" });
    expect(screen.queryByRole("button", { name: "Start a draft" })).toBeNull();
  });

  it("shows the selected template when one is chosen while the create form is open", async () => {
    const { client } = fakeClient(answers);
    show(client, all);
    fireEvent.click(await screen.findByRole("button", { name: "New template" }));
    await screen.findByLabelText("Host names (one per line)");
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    expect(await screen.findByText("The shop")).toBeTruthy();
    expect(screen.queryByLabelText("Host names (one per line)")).toBeNull();
  });

  it("deactivates the open template with its version, and offers Reactivate on an inactive one", async () => {
    const { client, calls } = fakeClient({ ...answers, "POST /api/v1/templates/{templateId}/deactivate": () => ({ ...template, status: "inactive" }) });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    fireEvent.click(await screen.findByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    const post = calls.find((c) => c.method === "POST");
    expect(post?.path).toBe("/api/v1/templates/{templateId}/deactivate");
    expect((post?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v2"');
    cleanup();
    const inactive = fakeClient({ ...answers, "GET /api/v1/templates/{templateId}": () => ({ ...template, status: "inactive" }) });
    show(inactive.client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    expect(await screen.findByRole("button", { name: "Reactivate" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Deactivate" })).toBeNull();
  });

  it("publishes a draft without errors after asking", async () => {
    const clean = { ...draftVersion, errorCount: 0, errors: [] };
    const { client, calls } = fakeClient({ ...answers, "GET /api/v1/template-versions/{versionId}": () => clean, "POST /api/v1/template-versions/{versionId}/publish": () => publishedVersion });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    await screen.findAllByRole("button", { name: "Open" });
    fireEvent.click(await screen.findByRole("button", { name: "Publish" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Publish" }));
    await waitFor(() => expect(calls.some((c) => c.method === "POST")).toBe(true));
    expect(calls.find((c) => c.method === "POST")?.path).toBe("/api/v1/template-versions/{versionId}/publish");
  });

  it("edits the pool one name per line, lower-cased, and sends only what changed with the version of the record", async () => {
    const { client, calls } = fakeClient({ ...answers, "PATCH /api/v1/templates/{templateId}": () => template });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    const pool = (await screen.findByLabelText("Host names (one per line)")) as HTMLTextAreaElement;
    expect(pool.value).toBe("shopa\nshopb"); // the pool as it is, one name per line
    fireEvent.change(pool, { target: { value: "shopa\nshopb\nShopC" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PATCH")).toBe(true));
    const patch = calls.find((c) => c.method === "PATCH");
    expect(patch?.options?.body).toEqual({ hostNames: ["shopa", "shopb", "shopc"] });
    expect((patch?.options?.headers as Record<string, string>)["If-Match"]).toBe('"v2"');
  });

  it("changes the name and the description without sending the pool", async () => {
    const { client, calls } = fakeClient({ ...answers, "PATCH /api/v1/templates/{templateId}": () => template });
    show(client, all);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    fireEvent.change(await screen.findByRole("textbox", { name: "Name" }), { target: { value: "web-shop-2" } });
    fireEvent.change(screen.getByRole("textbox", { name: "Description" }), { target: { value: "" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PATCH")).toBe(true));
    expect(calls.find((c) => c.method === "PATCH")?.options?.body).toEqual({ name: "web-shop-2", description: null });
  });

  it("offers no Edit to a person without the update right", async () => {
    const { client } = fakeClient(answers);
    show(client, ["Templates.Templates.Read"]);
    fireEvent.click(await screen.findByRole("link", { name: "web-shop" }));
    await screen.findByText("The shop");
    expect(screen.queryByRole("button", { name: "Edit" })).toBeNull();
  });
});
