import { fireEvent, screen, within } from "@testing-library/svelte";
import { expect, test } from "vitest";
import { json, type Routes } from "../../fixtures/index.ts";
import { nodes } from "../../fixtures/server.ts";
import { button, field, nextState, openSection, press, settle, testPage, type } from "../../fixtures/testing.ts";
import { toasts } from "../../kit/toast.svelte.ts";
import { setLang } from "../../lib/lang.svelte.ts";
import { NodesPage } from "./index.ts";

testPage();
const open = (routes: Routes = {}) => openSection(NodesPage, { "GET /api/nodes": nodes, ...routes }, { mode: "server", tab: "nodes" });
const row = (name: string) => screen.getByRole("row", { name: new RegExp(name) });
const actions = (name: string) => within(row(name)).queryAllByRole("button").map((one) => one.textContent);

test("the buttons follow the status, and a node without a name shows its id", async () => {
  await open();
  expect(actions("n3")).toEqual(["Approve", "Rename"]);
  expect(actions("office")).toEqual(["Revoke", "Rename"]);
  expect(actions("old-desktop")).toEqual(["Rename"]);
  expect(row("office").textContent).toContain("online");
  expect(row("laptop").textContent).toContain("last seen");
});

test("an approval is sent at once, and the list and the projects load again", async () => {
  const list = nodes();
  let states = 0;
  const panel = await open({
    "GET /api/nodes": () => list,
    "POST /api/nodes/n3/approve": () => { list.nodes[2]!.status = "approved"; return {}; },
  });
  panel.store.subscribe(() => states++);
  await press("Approve");
  expect(toasts.text).toBe("Node approved");
  expect(actions("n3")).toEqual(["Revoke", "Rename"]);
  await settle(300);
  expect(states).toBe(1);
});

test("a node is revoked only after the question", async () => {
  let revoked = 0;
  await open({ "POST /api/nodes/n1/revoke": () => { revoked++; return {}; } });
  await press("Revoke", row("office"));
  await press("Keep it");
  expect(revoked).toBe(0);
  await press("Revoke", row("office"));
  expect(screen.getByRole("dialog").textContent).toContain("Revoke node office?");
  await press("Revoke", screen.getByRole("dialog"));
  expect(revoked).toBe(1);
  expect(screen.queryByRole("dialog")).toBeNull();
});

test("a name that is being edited survives a new list, a snapshot and another language", async () => {
  const sent: unknown[] = [];
  const panel = await open({ "POST /api/nodes/n3/approve": () => ({}), "POST /api/nodes/n1/rename": ({ body }) => { sent.push(body); return {}; } });
  await press("Rename", row("office"));
  const input = field("Node name");
  expect(document.activeElement).toBe(input);
  await type(input, "  main office ");
  await press("Approve");
  await nextState(panel);
  panel.ui.tab = "tasks";
  await settle();
  panel.ui.tab = "nodes";
  setLang("ru");
  await settle();
  expect(field("Имя ноды")).toBe(input);
  expect(input.value).toBe("  main office ");
  setLang("en");
  await fireEvent.keyDown(input, { key: "Enter" });
  await settle();
  expect(sent).toEqual([{ name: "main office" }]);
  expect(screen.queryByLabelText("Node name")).toBeNull();
});

test("an empty name is refused, a failed save keeps the text, Escape gives up", async () => {
  await open({ "POST /api/nodes/n1/rename": () => json({ error: "the name is taken" }, 409) });
  await press("Rename", row("office"));
  await type(field("Node name"), "  ");
  await press("Save");
  expect(toasts.text).toBe("A node name is 1 to 64 characters");
  await type(field("Node name"), "laptop");
  await press("Save");
  expect(toasts.text).toBe("Failed: the name is taken");
  expect(field("Node name").value).toBe("laptop");
  await fireEvent.keyDown(field("Node name"), { key: "Escape" });
  expect(button("Rename", row("office"))).toBeTruthy();
});

test("an error can be retried, and then no nodes yet", async () => {
  let works = false;
  await open({ "GET /api/nodes": () => (works ? { nodes: [] } : json({ error: "the database is locked" }, 500)) });
  expect(screen.getByRole("alert").textContent).toContain("the database is locked");
  works = true;
  await press("Retry");
  expect(screen.queryByRole("alert")).toBeNull();
  expect(screen.getByText("No nodes yet")).toBeTruthy();
});

test("the list loads each time the tab opens", async () => {
  let asked = 0;
  const { ui } = await open({ "GET /api/nodes": () => { asked++; return nodes(); } });
  ui.tab = "tasks";
  await settle(120_000);
  expect(asked).toBe(1);
  ui.tab = "nodes";
  await settle();
  expect(asked).toBe(2);
});
