import { fireEvent, screen, within } from "@testing-library/svelte";
import { beforeEach, describe, expect, test, vi } from "vitest";
import { answer, json } from "../../fixtures/index.ts";
import { settingsRoutes } from "../../fixtures/settings.ts";
import { button, field, nextState, openSection, press, settle, testPage, type } from "../../fixtures/testing.ts";
import { setLang } from "../../lib/lang.svelte.ts";
import { openProjectSettings, ProjectSettingsWindow } from "./index.ts";
import type { ConfigAnswer, ConfigSection } from "./types.ts";

testPage();
// The reader asks for less motion: the media query of Svelte is read once, before a test could answer it.
const motion = vi.hoisted(() => ({ current: false }));
vi.mock("svelte/motion", async (original) => ({ ...(await original<object>()), prefersReducedMotion: motion }));
const TOOLS = { opencode: ["alpha/small", "beta/large"], tools: [
  { id: "claude", name: "Claude Code", state: "ok", why: "", models: [], session: true, efforts: ["low", "high"] },
  { id: "opencode", name: "opencode", state: "ok", why: "", models: ["alpha/small", "beta/large"], session: true, efforts: ["low"] },
  { id: "codex", name: "Codex", state: "ok", why: "", models: ["gpt-6"], session: true, efforts: ["low", "high"] },
  { id: "qwen", name: "Qwen Code", state: "missing", why: "not installed", models: [], session: true },
  { id: "custom-one", name: "One", state: "ok", why: "", models: [], session: false, reviews: true, custom: true },
] } as unknown as NonNullable<ConfigAnswer["models"]>;

const SECTIONS: ConfigSection[] = [
  { id: "gen", title: "General", intro: "", fields: [
    { label: "Base branch", hint: "", kind: "controls", controls: [{ key: "base_branch", kind: "text" }] },
    { label: "Tasks at once", hint: "how many run together", kind: "controls", controls: [{ key: "concurrency", kind: "num", unit: "tasks" }] },
    { label: "Require CI", hint: "", kind: "controls", controls: [{ key: "require_ci", kind: "seg", choices: [{ value: "auto", label: "Auto" }, { value: true, label: "Always" }] }] },
    { label: "After the merge", hint: "", kind: "list", controls: [{ key: "after_merge", kind: "list", empty: "Nothing runs." }] },
  ] },
  { id: "models", title: "Models", intro: "", fields: [
    { label: "Worker", hint: "", kind: "role", controls: [{ key: "worker_tool", kind: "tool", session: true }, { key: "worker_model", kind: "model", tool_key: "worker_tool", required: true }, { key: "worker_effort", kind: "effort", tool_key: "worker_tool" }] },
    { label: "Reviewer", hint: "", kind: "role", controls: [{ key: "reviewer_tool", kind: "tool" }, { key: "reviewer_model", kind: "model", tool_key: "reviewer_tool" }, { key: "reviewer_effort", kind: "effort", tool_key: "reviewer_tool" }] },
  ] },
];
type Values = Record<string, [value: unknown, builtIn: unknown, set?: boolean]>;
const VALUES: Values = {
  base_branch: ["develop", "master", true], concurrency: [2, 2], require_ci: ["auto", "auto"], after_merge: [["npm ci"], [], true],
  worker_tool: ["claude", "claude"], worker_model: ["opus", "opus"], worker_effort: ["high", "high"],
  reviewer_tool: ["opencode", "opencode"], reviewer_model: ["alpha/small", "alpha/small"], reviewer_effort: ["", ""],
};
const config = (more: Values = {}, models: ConfigAnswer["models"] = TOOLS): ConfigAnswer => ({
  file: ".aiflow/config.json", sections: SECTIONS, claude_models: [["opus", "Opus"], ["sonnet", "Sonnet"]], efforts: ["low", "high"], ...(models && { models }),
  options: Object.entries({ ...VALUES, ...more }).map(([key, [value, builtIn, is_set = false]]) => ({ key, value, default: builtIn, is_set })),
});

let sent: Record<string, unknown>[];
beforeEach(() => void (sent = []));
const actions = (...names: string[]) => sent.filter(({ action }) => names.includes(String(action)));
const saved = () => actions("set_project_config", "set_default_config").map(({ value }) => value);
const open = async (handlers: Parameters<typeof settingsRoutes>[0] = {}, project: string | null = "shop-api", mode: "local" | "server" = "local") => {
  const panel = await openSection(ProjectSettingsWindow, settingsRoutes({ get_project_config: () => config(), get_default_config: () => config(), set_project_config: () => config(), ...handlers }, sent), { mode });
  openProjectSettings(panel, project);
  await settle();
  return panel;
};
const row = (name: string) => screen.getByRole("group", { name });
const section = (name: string) => press(new RegExp(`^${name}`), screen.getByRole("navigation"));
const save = () => press("Save");
const status = () => screen.getAllByRole("status").at(-1)!.textContent;
const window_ = () => screen.queryByRole("dialog", { name: /Project settings/ });

describe("what is sent", () => {
  test("only what has changed, and nothing when the change is taken back", async () => {
    await open();
    expect(screen.getByRole("heading", { level: 2 }).textContent).toBe("Project settings — shop-api");
    expect(button("Save").disabled).toBe(true);
    await type(field("Base branch"), "main");
    expect(status()).toBe("Not saved: 1 option");
    await type(field("Base branch"), "develop");
    expect(status()).toBe("No changes");
    await type(field("Tasks at once"), "4");
    await fireEvent.click(within(row("Require CI")).getByRole("radio", { name: "Always" }));
    await save();
    expect(actions("set_project_config")).toEqual([{ action: "set_project_config", project: "shop-api", value: { set: { concurrency: 4, require_ci: true }, reset: [] } }]);
    expect(status()).toMatch(/^Saved to/);
  });

  test("Reset takes the option out of the file; a default that was not in the file does not go there", async () => {
    await open();
    await press("Reset “Base branch” to the default");
    expect(field("Base branch").value).toBe("master");
    await type(field("Tasks at once"), "3");
    await type(field("Tasks at once"), "2");
    await save();
    expect(saved()).toEqual([{ set: {}, reset: ["base_branch"] }]);
  });

  test("the defaults of all projects have their own action", async () => {
    await open({ set_default_config: () => config() }, null);
    expect(screen.getByRole("heading", { level: 2 }).textContent).toBe("Defaults for all projects");
    await type(field("Tasks at once"), "3");
    await save();
    expect(actions("set_default_config")).toEqual([{ action: "set_default_config", value: { set: { concurrency: 3 }, reset: [] } }]);
  });

  test("lines are added once and removed; a line that is typed but not added is not sent", async () => {
    await open();
    const list = row("After the merge");
    const input = within(list).getByRole("textbox");
    await type(input, "npm ci");
    await fireEvent.keyDown(input, { key: "Enter" });
    expect(within(list).getAllByRole("listitem")).toHaveLength(1);
    await type(input, " npm test ");
    await press("Add", list);
    await press("Remove npm ci", list);
    await type(input, "half of a l");
    await save();
    expect(saved()).toEqual([{ set: { after_merge: ["npm test"] }, reset: [] }]);
    expect(within(row("After the merge")).getByRole<HTMLInputElement>("textbox").value).toBe("half of a l");
  });

  test("a value that is not a number goes to the service, which refuses it at the option", async () => {
    await open({ set_project_config: () => json({ error: "one option is wrong", fields: { concurrency: "a whole number" } }, 400) });
    await type(field("Tasks at once"), "");
    await section("Models");
    const scrolled: Element[] = [];
    Element.prototype.scrollIntoView = function () { scrolled.push(this); };
    await save();
    expect(saved()).toEqual([{ set: { concurrency: "" }, reset: [] }]);
    expect(status()).toBe("One option is wrong");
    expect(scrolled).toEqual([row("Tasks at once")]);
    expect(within(row("Tasks at once")).getByRole("alert").textContent).toBe("a whole number");
    await type(field("Tasks at once"), "3");
    expect(within(row("Tasks at once")).queryByRole("alert")).toBeNull();
    expect(status()).toBe("Not saved: 1 option");
  });

  test("a change made while a save runs stays a change", async () => {
    let answerNow = () => {};
    await open({ set_project_config: () => new Promise((resolve) => (answerNow = () => resolve(config({ concurrency: [3, 2, true] })))) });
    await type(field("Tasks at once"), "3");
    await save();
    await type(field("Base branch"), "main");
    answerNow();
    await settle();
    expect(status()).toBe("Not saved: 1 option");
    expect(field("Tasks at once").value).toBe("3");
    expect(field("Base branch").value).toBe("main");
  });
});

describe("the role row", () => {
  const model = (role: string) => button(new RegExp(`^${role} — model`));
  beforeEach(() => void (sent = []));

  test("another tool takes its first model and no effort", async () => {
    await open();
    await section("Models");
    await fireEvent.click(within(row("Worker")).getByRole("radio", { name: "Codex" }));
    await settle();
    expect(model("Worker").textContent).toContain("gpt-6");
    await save();
    expect(saved()).toEqual([{ set: { worker_tool: "codex", worker_model: "gpt-6", worker_effort: "" }, reset: [] }]);
  });

  test("a tool that cannot do the work of the role cannot be chosen, and says why", async () => {
    await open();
    await section("Models");
    const tool = (role: string, name: RegExp) => within(row(role)).getByRole("radio", { name });
    expect(tool("Worker", /Qwen Code · not installed/).getAttribute("title")).toContain("Connect it in aiflow settings");
    expect(tool("Worker", /^One/).getAttribute("aria-disabled") ?? String((tool("Worker", /^One/) as HTMLButtonElement).disabled)).toBe("true");
    expect(tool("Reviewer", /^One/).getAttribute("aria-disabled") ?? String((tool("Reviewer", /^One/) as HTMLButtonElement).disabled)).toBe("false");
  });

  test("a tool and a model that only the file knows are shown and kept", async () => {
    await open({ get_project_config: () => config({ worker_tool: ["gone", "claude", true], worker_model: ["old-1", "opus", true], reviewer_model: ["beta/retired", "alpha/small", true] }) });
    await section("Models");
    expect(within(row("Worker")).getByRole("radio", { name: /gone · no such CLI/ }).getAttribute("aria-checked")).toBe("true");
    expect(within(row("Worker")).getByRole<HTMLInputElement>("textbox").value).toBe("old-1");
    expect(model("Reviewer").textContent).toContain("beta/retired");
    expect(status()).toBe("No changes");
  });

  test("a typed opencode model that is not in the list needs a confirmation", async () => {
    await open();
    await section("Models");
    await fireEvent.click(model("Reviewer"));
    await settle();
    await type(screen.getByRole("combobox"), "just-words");
    expect(screen.queryByText(/^Use/)).toBeNull();
    await type(screen.getByRole("combobox"), "gamma/new");
    await fireEvent.click(screen.getByText("Use “gamma/new”"));
    await save();
    expect(saved()).toEqual([]);
    await press("Cancel");
    await save();
    await press("Save anyway");
    expect(saved()).toEqual([{ set: { reviewer_model: "gamma/new" }, reset: [] }]);
  });

  test("an empty list of tools is loaded, but never on the server", async () => {
    const empty = () => config({}, { opencode: [], tools: [] });
    await open({ get_project_config: empty, get_tools: () => ({ tools: TOOLS.tools }) });
    await section("Models");
    expect(within(row("Worker")).getByRole("radio", { name: "Codex" })).toBeTruthy();
    expect(actions("get_tools")).toHaveLength(1);
  });

  test("the options are there at once, the lists of models come later in any order and keep the draft", async () => {
    let models = () => {};
    let tools = () => {};
    await open({
      get_project_config: ({ value }) => ((value as { cached?: boolean } | undefined)?.cached
        ? config({}, { opencode: [], loading: true, tools: TOOLS.tools!.slice(0, 2), tools_old: true })
        : new Promise((resolve) => (models = () => resolve(config({ base_branch: ["other", "master", true] }))))),
      get_tools: () => new Promise((resolve) => (tools = () => resolve({ tools: TOOLS.tools }))),
    });
    await type(field("Base branch"), "main");
    await section("Models");
    const names = () => within(within(row("Worker")).getByRole("radiogroup", { name: /tool/ })).getAllByRole("radio").length;
    expect(names()).toBe(2);
    tools();
    await settle();
    expect(names()).toBe(5);
    await fireEvent.click(model("Reviewer"));
    await settle();
    expect(screen.getByText("The list of models is being updated…")).toBeTruthy();
    models();
    await settle();
    expect(screen.queryByText("The list of models is being updated…")).toBeNull();
    expect(screen.getByText("beta/large")).toBeTruthy();
    expect(names()).toBe(5);
    await section("General");
    expect(field("Base branch").value).toBe("main");
    await press("Undo changes");
    expect(field("Base branch").value).toBe("develop");
  });

  test("the server shows the saved tool as it is and asks for nothing local", async () => {
    await open({ get_project_config: () => config({}, { opencode: [], tools: [] }) }, "n1/shop-api", "server");
    await section("Models");
    const tools = within(row("Worker")).getByRole("radiogroup", { name: /tool/ });
    expect(within(tools).getAllByRole("radio").map((one) => one.textContent!.trim())).toEqual(["Claude Code"]);
    await fireEvent.click(within(row("Worker")).getByRole("radio", { name: "low" }));
    await save();
    expect(sent.map(({ action, project }) => [action, project])).toEqual([["get_project_config", "n1/shop-api"], ["set_project_config", "n1/shop-api"]]);
  });
});

describe("the groups of a section", () => {
  const grouped = (): ConfigAnswer => ({
    ...config(),
    sections: [SECTIONS[0]!, { ...SECTIONS[1]!, groups: [{ id: "worker", title: "Workers" }, { id: "reviewer", title: "Reviews" }],
      fields: SECTIONS[1]!.fields.map((one) => ({ ...one, group: one.label.toLowerCase() })) }],
  });
  const menu = () => screen.getByRole("navigation");
  const item = (name: string) => within(menu()).getByRole("button", { name: new RegExp(`^${name}`) });
  // jsdom has no layout and no animations
  let lights: { group: string; frames: Keyframe[]; duration: unknown; cancelled: boolean }[];
  let scrolls: ScrollIntoViewOptions[];
  beforeEach(() => {
    lights = [];
    scrolls = [];
    motion.current = false;
    const running = new Map<Element, Animation[]>();
    Element.prototype.scrollIntoView = function (options) { scrolls.push(options as ScrollIntoViewOptions); };
    Element.prototype.getAnimations = function () { return running.get(this) ?? []; };
    Element.prototype.animate = function (this: Element, frames, options) {
      const light = { group: this.querySelector("h4")!.textContent!, frames: frames as Keyframe[], duration: (options as KeyframeAnimationOptions).duration, cancelled: false };
      lights.push(light);
      const animation = { cancel: () => (light.cancelled = true) } as unknown as Animation;
      running.set(this, [animation]);
      return animation;
    };
  });
  const pick = async (name: string) => { await fireEvent.click(item(name)); await settle(); };

  test("stand in the menu under their section, with the number of options and the mark of changes", async () => {
    await open({ get_project_config: grouped });
    expect(within(menu()).getAllByRole("button").map((one) => one.textContent!.replace(/\s+/g, " ").trim())).toEqual(["General 4", "Models 6", "Workers 3", "Reviews 3"]);
    await section("Models");
    await fireEvent.click(within(row("Worker")).getByRole("radio", { name: "Codex" }));
    await settle();
    expect(within(item("Workers")).getByRole("img", { name: /changed/ })).toBeTruthy();
    expect(within(item("Reviews")).queryByRole("img")).toBeNull();
  });

  test("a press opens the section, clears the search, moves the focus to the group and lights it up once", async () => {
    await open({ get_project_config: grouped });
    await type(screen.getByRole("searchbox"), "tasks at");
    await pick("Reviews");
    expect(screen.getByRole<HTMLInputElement>("searchbox").value).toBe("");
    expect(document.activeElement!.textContent).toBe("Reviews");
    expect(lights).toHaveLength(1);
    expect(lights[0]).toMatchObject({ group: "Reviews", duration: 1600, cancelled: false });
    expect(scrolls).toEqual([{ block: "start", behavior: "smooth" }]);
    await pick("Reviews");
    expect(lights.map(({ cancelled }) => cancelled)).toEqual([true, false]);
  });

  test("the menu marks the section and the group that the reader is at, and a picked one until the reader scrolls", async () => {
    await open({ get_project_config: grouped });
    const marked = () => within(menu()).getAllByRole("button").filter((one) => one.getAttribute("aria-current") !== "false").map((one) => one.textContent!.trim().split(/\s/)[0]);
    expect(marked()).toEqual(["General"]);
    // A window of 400 px over 1500 px of options: the last group begins at 1200 and never reaches the top.
    const body = document.querySelector<HTMLElement>(".body")!;
    Object.defineProperties(body, { scrollHeight: { value: 1500 }, clientHeight: { value: 400 } });
    for (const [place, top] of [["section=gen", 20], ["section=models", 500], ["group=worker", 540], ["group=reviewer", 1200]] as const)
      body.querySelector(`[data-${place}]`)!.getBoundingClientRect = () => ({ top: top - body.scrollTop }) as DOMRect;
    const scroll = async (top: number) => { body.scrollTop = top; await fireEvent.scroll(body); await settle(); };
    await scroll(300);
    expect(marked()).toEqual(["General"]);
    await scroll(480); // the title of the section, above its first group
    expect(marked()).toEqual(["Models", "Workers"]);
    await scroll(1100);
    expect(marked()).toEqual(["Models", "Reviews"]);
    await section("General");
    await scroll(700); // the smooth scroll on its way
    expect(marked()).toEqual(["General"]);
    await pick("Workers");
    await scroll(1050);
    expect(marked()).toEqual(["Models", "Workers"]);
    await fireEvent.wheel(body);
    await scroll(1090);
    expect(marked()).toEqual(["Models", "Reviews"]);
    await type(screen.getByRole("searchbox"), "tasks at");
    expect(marked()).toEqual([]);
  });

  test("search finds the options of a group by its title", async () => {
    await open({ get_project_config: grouped });
    await type(screen.getByRole("searchbox"), "reviews");
    expect(screen.getAllByRole("group").map((one) => one.getAttribute("aria-label"))).toEqual(["Reviewer"]);
  });

  test("all sections are in one scroll, and a press on a section scrolls to its title", async () => {
    await open({ get_project_config: grouped });
    const targets: Element[] = [];
    Element.prototype.scrollIntoView = function () { targets.push(this); };
    const all = () => screen.getAllByRole("heading", { level: 3 }).map((one) => one.textContent);
    expect(all()).toEqual(["General", "Models"]);
    await section("Models");
    expect(all()).toEqual(["General", "Models"]);
    expect(row("Base branch")).toBeTruthy();
    expect(targets).toEqual([screen.getByRole("heading", { level: 3, name: "Models" })]);
  });

  test("a press from another section marks the section of the group", async () => {
    await open({ get_project_config: grouped });
    await pick("Reviews");
    expect(item("Models").getAttribute("aria-current")).toBe("true");
    expect(document.activeElement!.textContent).toBe("Reviews");
    expect(scrolls).toHaveLength(1);
    await vi.waitFor(() => expect(lights.map(({ group }) => group)).toEqual(["Reviews"]));
  });

  test("with reduced motion the scroll is instant and the light does not fade", async () => {
    motion.current = true;
    await open({ get_project_config: grouped });
    await pick("Workers");
    expect(scrolls).toEqual([{ block: "start", behavior: "auto" }]);
    expect(lights).toHaveLength(1);
    expect(lights[0]!.frames[1]!.offset).toBe(0.99);
  });

  test("a section of an older node has no groups", async () => {
    await open();
    await section("Models");
    expect(within(menu()).getAllByRole("button")).toHaveLength(2);
    expect(screen.queryByRole("heading", { level: 4 })).toBeNull();
    expect(row("Worker")).toBeTruthy();
  });
});

describe("the window", () => {
  const escape = async () => { await fireEvent.keyDown(document.activeElement!, { key: "Escape" }); await settle(); };

  test("search finds a name, a hint and a key; a refused option stays among the found ones", async () => {
    await open({ set_project_config: () => json({ error: "wrong", fields: { base_branch: "no such branch", concurrency: "too many" } }, 400) });
    const search = screen.getByRole("searchbox");
    await type(search, "together");
    expect(row("Tasks at once")).toBeTruthy();
    await type(search, "WORKER_MODEL");
    expect(screen.getAllByRole("group")).toHaveLength(1);
    await type(search, "tasks at");
    await type(field("Tasks at once"), "99");
    await save();
    expect(within(row("Tasks at once")).getByRole("alert").textContent).toBe("too many");
    expect(screen.queryByRole("group", { name: "Base branch" })).toBeNull();
    await type(search, "nothing like this");
    expect(screen.getByText("No options match “nothing like this”")).toBeTruthy();
    await press("Clear search");
    expect(document.activeElement).toBe(search);
    expect(row("Base branch")).toBeTruthy();
  });

  test("Escape closes a list of models, then asks because of the changes, then closes", async () => {
    await open();
    await type(field("Tasks at once"), "3");
    await section("Models");
    await fireEvent.click(button(/^Reviewer — model/));
    await settle();
    await escape();
    expect(screen.queryByRole("combobox")).toBeNull();
    expect(window_()).toBeTruthy();
    await escape();
    expect(screen.getByRole("dialog", { name: "Close without saving?" })).toBeTruthy();
    await escape();
    expect(screen.queryByRole("dialog", { name: "Close without saving?" })).toBeNull();
    expect(window_()).toBeTruthy();
    await press("Close");
    await press("Close without saving");
    expect(window_()).toBeNull();
    expect(saved()).toEqual([]);
  });

  test("without changes it closes at once", async () => {
    await open();
    await escape();
    expect(window_()).toBeNull();
  });

  test("the draft survives a snapshot and another language, whose texts are new", async () => {
    const panel = await open();
    await type(field("Base branch"), "mai");
    const input = field("Base branch");
    await nextState(panel);
    expect(field("Base branch")).toBe(input);
    setLang("ru");
    await settle();
    expect(actions("get_project_config")).toHaveLength(2);
    expect(field("Base branch").value).toBe("mai");
    expect(status()).toBe("Не сохранено: 1 опция");
    await press("Отменить изменения");
    expect(field("Base branch").value).toBe("develop");
  });

  test("an answer for a window that is closed or shows another project is dropped", async () => {
    const waiting: Record<string, () => void> = {};
    const panel = await open({ get_project_config: ({ project }) => new Promise((resolve) => (waiting[String(project)] = () => resolve(config({ base_branch: [String(project), "master", true] })))) });
    openProjectSettings(panel, "infra");
    await settle();
    waiting["shop-api"]!();
    await settle();
    expect(screen.getByText("Loading…")).toBeTruthy();
    waiting["infra"]!();
    await settle();
    expect(field("Base branch").value).toBe("infra");
  });

  test("an error can be retried", async () => {
    let works = false;
    await open({ get_project_config: () => (works ? config() : json({ error: "not JSON" }, 500)) });
    expect(screen.getByRole("alert").textContent).toContain("Could not load settings: not JSON");
    works = true;
    await press("Retry");
    expect(field("Base branch")).toBeTruthy();
  });

  test("every option of the service has its row", async () => {
    await open({ get_project_config: () => answer("projectConfig") });
    // Two groups can have options with the same name.
    const labels = answer("projectConfig").sections.flatMap(({ fields }) => fields.map(({ label }) => label));
    const rows = [...document.querySelectorAll(".body .field")].map((one) => one.getAttribute("aria-label"));
    expect(rows.sort()).toEqual(labels.sort());
  });
});
