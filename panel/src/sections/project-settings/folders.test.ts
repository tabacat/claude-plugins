import { fireEvent, screen, within } from "@testing-library/svelte";
import { beforeEach, describe, expect, test } from "vitest";
import { fixture, json } from "../../fixtures/index.ts";
import { settingsRoutes } from "../../fixtures/settings.ts";
import { button, field, nextState, openSection, press, settle, testPage, type } from "../../fixtures/testing.ts";
import { toasts } from "../../kit/toast.svelte.ts";
import { setLang } from "../../lib/lang.svelte.ts";
import type { PanelOptions } from "../../lib/panel.svelte.ts";
import type { ProjectFolder } from "../../lib/types.ts";
import { canonical, diskStatus, lastPart, newFolder, preview, problem, samePath } from "./folders.ts";
import { openProjectSettings, ProjectSettingsWindow } from "./index.ts";
import type { ConfigAnswer, Folder } from "./types.ts";

testPage();
const folder = (label: string, more: Partial<Folder> = {}): Folder => ({ path: `C:\\work\\${label}`, label, description: "", access: "read", roles: ["planner", "worker"], ...more });

test("the same folder written in another way is the same", () => {
  expect(samePath("C:\\Work\\UI\\", "c:\\work\\ui")).toBe(true);
  expect(samePath("/srv/ui/", "/srv/ui")).toBe(true);
  expect(samePath("", "")).toBe(false);
  expect(samePath(undefined, "/srv")).toBe(false);
});

test("the form says the first thing that is missing", () => {
  const full = folder("ui");
  expect(problem({ ...full, path: " " }, [])).toBe("Enter a path");
  expect(problem({ ...full, label: "" }, [])).toBe("Give the folder a label");
  expect(problem(full, [folder("other", { path: "c:/work" }), folder("same", { path: "c:\\work\\UI" })])).toBe("This folder is already attached");
  expect(problem({ ...full, roles: [] }, [])).toBe("Choose who receives the folder");
  expect(problem(full, [folder("docs")])).toBe("");
});

test("a folder is kept with trimmed texts and its roles in one order", () => {
  expect(canonical({ path: " /srv ", label: "a ", roles: ["reviewer", "planner"], access: "other" as "read" })).toEqual({ path: "/srv", label: "a", description: "", access: "read", roles: ["planner", "reviewer"] });
  expect(canonical(newFolder()).roles).toEqual(["planner", "designer", "worker", "reviewer"]);
});

test("the last part of a path becomes the label", () => {
  expect(["C:\\work\\ui\\", "/srv/docs", "D:\\"].map(lastPart)).toEqual(["ui", "docs", "D:"]);
});

test("what the session reads about the folder", () => {
  expect(preview(folder("ui", { description: " icons ", access: "write" }))).toMatch(/\n- ui — C:\\work\\ui \(read and write\): icons$/);
  expect(preview(newFolder())).toMatch(/\n- <label> — <path> \(read-only\)$/);
});

test("what is known about the folder on the disk", () => {
  const disk = (more: Partial<ProjectFolder>) => diskStatus({ path: "", status: "ok", ...more } as ProjectFolder);
  expect(diskStatus(undefined).kind).toBe("unknown");
  expect(disk({ status: "missing" }).text).toBe("Not found on this computer — tasks go without it");
  expect(disk({ files: 1 }).text).toBe("Found · 1 file");
  expect(disk({ files: 10_000, files_capped: true, modified: new Date(2026, 11, 3, 9, 5).toISOString() }).text).toMatch(/^Found · 10,000\+ files · modified .*3.* at 09:05$/);
});

describe("in the window", () => {
  let sent: Record<string, unknown>[];
  beforeEach(() => void (sent = []));
  const [UI, DOCS] = [folder("ui"), folder("docs")];
  const config = (value: Folder[] | null): ConfigAnswer => ({
    file: ".aiflow/config.json", claude_models: [], efforts: [], models: { tools: undefined },
    sections: [{ id: "folders", title: "Folders", intro: "", fields: [{ label: "Attached folders", hint: "", kind: "folders", controls: [{ key: "folders", kind: "folders" }] }] }],
    options: [{ key: "folders", value, default: null, is_set: value !== null }],
  } as unknown as ConfigAnswer);
  const open = async (value: Folder[] | null = [UI, DOCS], options: Partial<PanelOptions> = {}, more: Parameters<typeof settingsRoutes>[0] = {}) => {
    const state = fixture("board", options.mode);
    state.lang = "en";
    const project = state.projects.find(({ name }) => name === "shop-api")!;
    project.folders = [{ path: UI.path, status: "ok", files: 3 }, { path: DOCS.path, status: "missing" }] as ProjectFolder[];
    const panel = await openSection(ProjectSettingsWindow, settingsRoutes({ get_project_config: () => config(value), set_project_config: () => config(value), ...more }, sent), { state: () => state, ...options });
    openProjectSettings(panel, project.key);
    await settle();
    return panel;
  };
  const card = (label: string) => screen.getByRole("group", { name: label });
  const saved = () => sent.filter(({ action }) => action === "set_project_config").map(({ value }) => value);

  test("a new folder reaches the values only with Attach", async () => {
    await open([UI]);
    await press("+ Attach a folder");
    expect(document.activeElement).toBe(field("Folder path"));
    expect(button("Attach").disabled).toBe(true);
    await type(field("Folder path"), "/srv/docs ");
    await type(field("Folder label"), "Docs");
    expect(button("Save").disabled).toBe(true);
    await fireEvent.click(button("planner"));
    await press("Attach");
    expect(document.activeElement).toBe(button("+ Attach a folder"));
    expect(card("Docs").textContent).toContain("Will be checked after saving");
    await press("Save");
    expect(saved()).toEqual([{ set: { folders: [UI, { path: "/srv/docs", label: "Docs", description: "", access: "read", roles: ["designer", "worker", "reviewer"] }] }, reset: [] }]);
  });

  test("an edit that changes nothing is no change; the last detached folder takes the option out of the file", async () => {
    await open([{ ...UI, roles: ["worker", "planner"] }]);
    await press("Edit the folder ui");
    await press("Save", screen.getByRole("group", { name: "Edit the folder ui" }));
    expect(button("Undo changes").disabled).toBe(true);
    await press("Detach the folder ui");
    expect(screen.getByText("No folders: task sessions see only the repository.")).toBeTruthy();
    await press("Save");
    expect(saved()).toEqual([{ set: {}, reset: ["folders"] }]);
  });

  test("another folder is detached while one is edited: the form stays with its folder", async () => {
    await open();
    await press("Edit the folder docs");
    await type(field("Folder label"), "Documents");
    await press("Detach the folder ui");
    expect(field("Folder label").value).toBe("Documents");
    await fireEvent.keyDown(field("Folder label"), { key: "Enter" });
    await settle();
    expect(card("Documents")).toBeTruthy();
    await press("Save");
    expect(saved()).toEqual([{ set: { folders: [{ ...DOCS, label: "Documents" }] }, reset: [] }]);
  });

  test("Escape in the form closes only the form", async () => {
    await open();
    await press("+ Attach a folder");
    await fireEvent.keyDown(field("Folder path"), { key: "Escape" });
    await settle();
    expect(screen.queryByLabelText("Folder path")).toBeNull();
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  test("the form survives a snapshot and another language", async () => {
    const panel = await open();
    await press("+ Attach a folder");
    await type(field("Folder path"), "/srv/ne");
    await nextState(panel);
    setLang("ru");
    await settle();
    expect(field("Путь к папке").value).toBe("/srv/ne");
  });

  test("a folder that is there can be opened, one that is missing asks for another path", async () => {
    await open();
    expect(button("Open the folder docs in the file explorer").disabled).toBe(true);
    await press("Open the folder ui in the file explorer");
    expect(sent.at(-1)).toEqual({ action: "open_attached_folder", project: "shop-api", value: UI.path });
    expect(within(card("ui")).getByRole("status").textContent).toContain("opened in the file explorer");
    await press("Set another path");
    expect(field("Folder path").value).toBe(DOCS.path);
  });

  test("a folder that does not open says why", async () => {
    await open([UI], {}, { open_attached_folder: () => json({ error: "no access" }, 500) });
    await press("Open the folder ui in the file explorer");
    expect(toasts.text).toBe("no access");
  });

  test("the desktop app has its own window for the path, and it gives the label", async () => {
    await open([], { desktop: { pickFolder: async () => "C:\\work\\icons" } as unknown as NonNullable<PanelOptions["desktop"]> });
    await press("+ Attach a folder");
    await press("Choose…");
    expect([field("Folder path").value, field("Folder label").value]).toEqual(["C:\\work\\icons", "icons"]);
  });

  test("the server cannot open a folder of another computer", async () => {
    await open([UI], { mode: "server" });
    expect(within(card("ui")).queryByRole("button", { name: /^Open/ })).toBeNull();
    expect(within(card("ui")).getByRole("button", { name: /^Edit/ })).toBeTruthy();
  });
});
