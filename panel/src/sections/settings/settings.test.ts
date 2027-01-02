import { cleanup, fireEvent, screen, within } from "@testing-library/svelte";
import { beforeEach, describe, expect, test, vi } from "vitest";
import { answer, fixture, json, type Routes } from "../../fixtures/index.ts";
import { settingsRoutes } from "../../fixtures/settings.ts";
import { button, field, nextState, openSection, press, settle, testPage, type } from "../../fixtures/testing.ts";
import { toasts } from "../../kit/toast.svelte.ts";
import { lang, setLang } from "../../lib/lang.svelte.ts";
import type { NodeLink } from "../../lib/types.ts";
import { SettingsPage } from "./index.ts";

testPage();
type Handlers = Parameters<typeof settingsRoutes>[0];
let sent: Record<string, unknown>[];
beforeEach(() => void (sent = []));
const open = (handlers: Handlers = {}, options: Parameters<typeof openSection>[2] & { routes?: Routes } = {}) =>
  openSection(SettingsPage, { ...settingsRoutes(handlers, sent), ...options.routes }, { tab: "settings", ...options });
const actions = (...names: string[]) => sent.filter(({ action }) => names.includes(String(action)));
const refuse = (error = "the file is read-only") => () => json({ error }, 500);
/** An answer that the test gives later. */
function later<R>() {
  let give = (_: R) => {};
  return { answer: () => new Promise<never>((resolve) => (give = resolve as typeof give)), give: async (value: R) => { give(value); await settle(); } };
}
const card = (name: string) => screen.getByRole("region", { name: new RegExp(`^${name}`) });
const number = (label: string) => field(label);

describe("machine settings", () => {
  test("a change shows at once and is sent with its name", async () => {
    await open();
    await fireEvent.change(field("Warn from"), { target: { value: "80" } });
    await fireEvent.click(screen.getByRole("radio", { name: /In an external terminal/ }));
    await fireEvent.click(field(/Remember open console tabs/));
    await fireEvent.click(field(/Close tab of a finished task/));
    await settle();
    expect(actions("set_limits_warn_percent", "set_session_open", "set_console_keep_tabs", "set_console_close_finished")).toEqual([
      { action: "set_limits_warn_percent", value: 80 },
      { action: "set_session_open", value: "terminal" },
      { action: "set_console_keep_tabs", value: false },
      { action: "set_console_close_finished", value: true },
    ]);
    expect(screen.getByRole("radio", { name: /In an external terminal/ }).getAttribute("aria-checked")).toBe("true");
  });

  test("a refusal brings the old value back", async () => {
    await open({ set_session_open: refuse(), set_limits_pace_notify: refuse() });
    await fireEvent.click(screen.getByRole("radio", { name: /In an external terminal/ }));
    await fireEvent.click(field(/notify if limit will run out before reset/));
    await settle();
    expect(toasts.text).toBe("Failed: the file is read-only");
    expect(screen.getByRole("radio", { name: /In the panel console/ }).getAttribute("aria-checked")).toBe("true");
    expect(field(/notify if limit will run out before reset/).checked).toBe(true);
  });

  test("each threshold of the permission is its own change: two quick ones both stay, off is null", async () => {
    await open({ set_limits_approval: ({ window }) => (window === "month" ? json({ error: "busy" }, 500) : { ok: true }) });
    const row = (name: string) => within(screen.getByRole("group", { name: `Permission threshold: ${name}` }));
    const threshold = (provider: string, window: string) => row(provider).getByLabelText<HTMLSelectElement>(window);
    const before = threshold("Claude", "week").value;
    expect(before).not.toBe("");
    await fireEvent.change(threshold("Claude", "5 hours"), { target: { value: "80" } });
    await fireEvent.change(threshold("opencode", "month"), { target: { value: "70" } });
    await fireEvent.change(threshold("Claude", "week"), { target: { value: "" } });
    await settle();
    expect(actions("set_limits_approval")).toEqual([
      { action: "set_limits_approval", provider: "claude", window: "five_hour", percent: 80 },
      { action: "set_limits_approval", provider: "opencode", window: "month", percent: 70 },
      { action: "set_limits_approval", provider: "claude", window: "week", percent: null },
    ]);
    expect([threshold("Claude", "5 hours").value, threshold("Claude", "week").value, threshold("opencode", "month").value]).toEqual(["80", "", ""]);
    expect(toasts.text).toBe("Failed: busy");
  });

  test("Claude keeps its permission thresholds even when absent from live providers", async () => {
    await open({}, { state: () => { const state = fixture("board"); state.limits!.providers = state.limits!.providers.filter(({ id }) => id !== "claude"); return state; } });
    expect(within(screen.getByRole("group", { name: "Permission threshold: Claude" })).getAllByRole("combobox")).toHaveLength(2);
  });

  test("Codex has thresholds for its two windows, also while it is disabled", async () => {
    await open({}, { state: () => { const state = fixture("board"); state.limits!.providers = state.limits!.providers.filter(({ id }) => id !== "codex"); return state; } });
    const row = within(screen.getByRole("group", { name: "Permission threshold: Codex" }));
    expect(row.getAllByRole("combobox")).toHaveLength(2);
    await fireEvent.change(row.getByLabelText("5 hours"), { target: { value: "80" } });
    await fireEvent.change(row.getByLabelText("week"), { target: { value: "60" } });
    await settle();
    expect(actions("set_limits_approval")).toEqual([
      { action: "set_limits_approval", provider: "codex", window: "five_hour", percent: 80 },
      { action: "set_limits_approval", provider: "codex", window: "week", percent: 60 },
    ]);
  });

  test("the limits say where the usage of Codex comes from, or why there is none", async () => {
    await open({}, { state: () => {
      const state = fixture("board");
      Object.assign(state.limits!.providers.find(({ id }) => id === "codex")!, { source_label: "from Codex by its own login, every 5 minutes" });
      return state;
    } });
    expect(card("Limits").textContent).toMatch(/Plus · from Codex by its own login, every 5 minutes · fetched at/);
    cleanup();
    await open({}, { state: () => {
      const state = fixture("board");
      Object.assign(state.limits!.providers.find(({ id }) => id === "codex")!, { source_label: "from Codex by its own login, every 5 minutes", status: "no_data", reason: "no_limits", note: "an API key has no limits", plan: null, windows: [] });
      return state;
    } });
    expect(card("Limits").textContent).toContain("from Codex by its own login, every 5 minutes · an API key has no limits");
  });

  test("Antigravity has thresholds for Gemini and Claude/GPT windows, also while disabled", async () => {
    await open({}, { state: () => { const state = fixture("board"); state.limits!.providers = state.limits!.providers.filter(({ id }) => id !== "antigravity" && id !== "antigravity_3p"); return state; } });
    const gemini = within(screen.getByRole("group", { name: "Permission threshold: Antigravity (Gemini)" }));
    const thirdParty = within(screen.getByRole("group", { name: "Permission threshold: Antigravity (Claude/GPT)" }));
    expect(gemini.getAllByRole("combobox")).toHaveLength(2);
    expect(thirdParty.getAllByRole("combobox")).toHaveLength(2);
    await fireEvent.change(gemini.getByLabelText("5 hours"), { target: { value: "75" } });
    await fireEvent.change(thirdParty.getByLabelText("week"), { target: { value: "85" } });
    await settle();
    expect(actions("set_limits_approval")).toEqual([
      { action: "set_limits_approval", provider: "antigravity", window: "five_hour", percent: 75 },
      { action: "set_limits_approval", provider: "antigravity_3p", window: "week", percent: 85 },
    ]);
  });

  test("the limits say where the usage of Antigravity comes from, or why there is none", async () => {
    await open({}, { state: () => {
      const state = fixture("board");
      Object.assign(state.limits!.providers.find(({ id }) => id === "antigravity")!, { source_label: "from Antigravity CLI by its own login, every 5 minutes" });
      return state;
    } });
    expect(card("Limits").textContent).toMatch(/from Antigravity CLI by its own login, every 5 minutes · fetched at/);
    cleanup();
    await open({}, { state: () => {
      const state = fixture("board");
      Object.assign(state.limits!.providers.find(({ id }) => id === "antigravity")!, { source_label: "from Antigravity CLI by its own login, every 5 minutes", status: "no_data", reason: "no_limits", note: "this Antigravity account has no subscription quotas", plan: null, windows: [] });
      return state;
    } });
    expect(card("Limits").textContent).toContain("from Antigravity CLI by its own login, every 5 minutes · this Antigravity account has no subscription quotas");
  });

  test("poll_setting checkbox renders only when a limits provider declares it", async () => {
    await open();
    const box = field(/every 5 minutes ask Claude/);
    expect(box.checked).toBe(true);
    await fireEvent.click(box);
    await settle();
    expect(actions("set_claude_usage_poll")).toEqual([{ action: "set_claude_usage_poll", value: false }]);

    cleanup();
    await open({
      get_machine_settings: () => {
        const values = answer("machine");
        values.limits_providers = values.limits_providers?.filter(({ id }) => id !== "claude");
        return values;
      },
    });
    expect(screen.queryByText(/Exact Claude data/)).toBeNull();
    expect(screen.queryByText(/every 5 minutes ask Claude/)).toBeNull();
  });

  test("two quick changes go one after another, and a refusal of the first does not undo the second", async () => {
    const first = later<Response>();
    let requests = 0;
    await open({ set_tick_seconds: () => (requests++ ? { ok: true } : first.answer()) });
    await type(number("Queue poll interval"), "20", true);
    await type(number("Queue poll interval"), "30", true);
    expect(requests).toBe(1);
    expect(number("Queue poll interval").value).toBe("30");
    await first.give(json({ error: "busy" }, 500));
    expect(requests).toBe(2);
    expect(number("Queue poll interval").value).toBe("30");
  });

  test("a number out of its limits is not sent, and the field has the saved one again", async () => {
    await open();
    for (const wrong of ["9", "", "12.5"]) {
      await type(number("Queue poll interval"), wrong, true);
      expect(number("Queue poll interval").value).toBe("45");
      expect(toasts.text).toBe("The interval is a whole number of seconds, at least 10");
    }
    await type(number("Panel port"), "70000", true);
    expect(number("Panel port").value).toBe("8765");
    expect(actions("set_tick_seconds", "set_ui_port")).toEqual([]);
  });

  test("a number that is being typed survives a snapshot, a save of another field, another tab and another language", async () => {
    const panel = await open();
    const input = number("Queue poll interval");
    await type(input, "12");
    await fireEvent.change(field("Warn from"), { target: { value: "95" } });
    await nextState(panel);
    panel.ui.tab = "tasks";
    await settle();
    panel.ui.tab = "settings";
    setLang("ru");
    await settle();
    expect(field("Интервал опроса очереди")).toBe(input);
    expect(input.value).toBe("12");
  });

  test("until the values come their controls are off, the rest works; a failure is said in the cards", async () => {
    const values = later<Response>();
    await open({ get_machine_settings: values.answer });
    expect(number("Panel port").disabled).toBe(true);
    expect((screen.getByRole("radio", { name: /Stable/ }) as HTMLButtonElement).disabled).toBe(true);
    expect(field(/Interface language/).disabled).toBe(false);
    expect(button("Default settings").disabled).toBe(false);
    await values.give(json({ error: "broken file" }, 500));
    expect(within(card("General")).getByRole("alert").textContent).toBe("Could not load settings: broken file");
    expect(within(card("Version")).queryByRole("alert")).toBeNull();
  });
});

describe("the port", () => {
  let found: string[];
  const go = vi.fn();
  /** Which addresses answer. */
  beforeEach(() => {
    found = [];
    go.mockReset();
    vi.stubGlobal("Image", class {
      onload = () => {};
      onerror = () => {};
      set src(url: string) {
        if (url) queueMicrotask(() => (found.some((one) => url.startsWith(one)) ? this.onload() : this.onerror()));
      }
    });
    vi.stubGlobal("location", { hash: "#settings", assign: go });
  });
  const moved = { set_ui_port: ({ value }: Record<string, unknown>) => ({ ui_port: value, url: `http://127.0.0.1:${value}/` }) };

  test("the page follows the panel when it answers at the new address", async () => {
    await open(moved);
    await type(number("Panel port"), "9001", true);
    expect(screen.getByText("The panel is moving to http://127.0.0.1:9001/…")).toBeTruthy();
    expect(go).not.toHaveBeenCalled();
    found = ["http://127.0.0.1:9001/icon"];
    await settle(1000);
    expect(go).toHaveBeenCalledExactlyOnceWith("http://127.0.0.1:9001/#settings");
  });

  test("no answer in 15 seconds: a link", async () => {
    await open(moved);
    await type(number("Panel port"), "9001", true);
    await settle(16_000);
    expect(screen.getByRole("link", { name: "http://127.0.0.1:9001/" })).toBeTruthy();
    expect(go).not.toHaveBeenCalled();
  });

  test("a busy port is refused", async () => {
    await open({ set_ui_port: refuse("the port is busy") });
    await type(number("Panel port"), "9001", true);
    expect(toasts.text).toBe("Failed: the port is busy");
    expect(number("Panel port").value).toBe("8765");
  });

  test("port 0 asks first", async () => {
    await open();
    await type(number("Panel port"), "0", true);
    expect(actions("set_ui_port")).toEqual([]);
    await press("Cancel");
    expect(number("Panel port").value).toBe("8765");
    await type(number("Panel port"), "0", true);
    await press("Turn the panel off");
    expect(actions("set_ui_port")).toEqual([{ action: "set_ui_port", value: 0 }]);
    expect(screen.getByText("The panel is off")).toBeTruthy();
  });
});

describe("the language", () => {
  const select = () => field(/Interface language/);
  const choose = async (value: string) => { await fireEvent.change(select(), { target: { value } }); await settle(); };

  test("the service changes it, and the page follows the next state", async () => {
    const state = fixture("board");
    state.lang = "en";
    await open({ set_lang: ({ value }) => { state.lang = value as "ru"; return { lang: value }; } }, { state: () => state });
    await choose("ru");
    expect(actions("set_lang")).toEqual([{ action: "set_lang", value: "ru" }]);
    expect(lang()).toBe("ru");
    expect(toasts.text).toBe("Язык интерфейса: русский");
  });

  test("a language that TAKT_LANG fixes returns the choice and says why", async () => {
    await open({ set_lang: () => ({ lang: "en" }) });
    await choose("ru");
    expect(toasts.text).toBe("The language is set by the service's TAKT_LANG variable");
    expect(select().value).toBe("en");
  });

  test("a refusal returns the choice", async () => {
    await open({ set_lang: refuse() });
    await choose("ru");
    expect(toasts.text).toBe("Failed: the file is read-only");
    expect(select().value).toBe("en");
  });
});

describe("the server of this computer", () => {
  const address = () => screen.queryByLabelText<HTMLInputElement>("Server address");
  const linked = (node: Partial<NodeLink>) => () => ({ ...fixture("board"), lang: "en" as const, node: { origin: "https://hub.example.com", ...node } as NodeLink });

  const code = () => field("Code from the server");
  const CODE = "7KQ2-M9XD-4TRB-W3HE";
  const fill = async () => {
    await type(address()!, " https://hub.example.com ");
    await type(code(), ` ${CODE} `);
  };

  test("connect with the address and the code", async () => {
    await open({ node_join: () => ({ status: "approved" }) });
    await fill();
    await press("Connect");
    expect(actions("node_join")).toEqual([{ action: "node_join", value: "https://hub.example.com", code: CODE }]);
    expect(toasts.text).toBe("Connected to the server");
    expect([address()!.value, code().value]).toEqual(["", ""]);
  });

  test("Connect needs both fields; a refusal is shown in the form, keeps what was typed and goes away with the next try", async () => {
    let works = false;
    await open({ node_join: () => (works ? { status: "approved" } : refuse("The server did not confirm the code")()) });
    expect(button("Connect").disabled).toBe(true);
    await type(address()!, "https://hub.example.com");
    expect(button("Connect").disabled).toBe(true);
    await fill();
    await press("Connect");
    expect(screen.getByRole("alert").textContent).toBe("The server did not confirm the code");
    expect(code().value.trim()).toBe(CODE);
    works = true;
    await press("Connect");
    expect(screen.queryByRole("alert")).toBeNull();
  });

  test("an outdated computer is asked to connect again: the address is there, only the code is missing", async () => {
    await open({}, { state: linked({ status: "outdated", state: "connect again" }) });
    expect(screen.getByText(/Connect the computer again/)).toBeTruthy();
    expect(address()!.value).toBe("https://hub.example.com");
    await type(code(), CODE);
    await press("Connect");
    expect(actions("node_join")).toEqual([{ action: "node_join", value: "https://hub.example.com", code: CODE }]);
  });

  test("a connected computer has no form but its fingerprint, and disconnects after a question", async () => {
    await open({}, { state: linked({ status: "approved", state: "connected", fingerprint: "3f9a 41c7" }) });
    expect(address()).toBeNull();
    expect(screen.getByText(/node fingerprint: 3f9a 41c7/)).toBeTruthy();
    await press("Disconnect");
    await press("Cancel");
    expect(actions("node_leave")).toEqual([]);
    await press("Disconnect");
    await press("Disconnect", screen.getByRole("dialog"));
    expect(actions("node_leave")).toHaveLength(1);
  });

  const link = () => screen.getByText("https://hub.example.com").closest(".node")!;

  test("a failed connection of an approved computer is marked and says why; the form stays away, Disconnect is there", async () => {
    await open({}, { state: linked({ status: "approved", state: "connected: error: connection refused", error: true }) });
    expect(link().classList.contains("failed")).toBe(true);
    expect(link().textContent).toContain("connected: error: connection refused");
    expect(address()).toBeNull();
    expect(button("Disconnect")).toBeTruthy();
  });

  test.each([{ status: "approved", error: false, failed: false }, { status: "outdated", error: false, failed: true }, { status: "revoked", error: false, failed: true }])(
    "$status without an error: marked as failed is $failed", async ({ failed, ...node }) => {
      await open({}, { state: linked(node) });
      expect(link().classList.contains("failed")).toBe(failed);
    });

  test.each([{ status: "revoked" }, { status: "not_joined" }] as Partial<NodeLink>[])("$status: the form is there again", async (node) => {
    await open({}, { state: linked(node) });
    expect(address()).toBeTruthy();
    expect(screen.getByText("https://hub.example.com")).toBeTruthy();
  });

  test("the chats go through the server until the user switches them off", async () => {
    await open({}, { state: linked({ status: "approved", state: "connected", chats: { state: "live" } }) });
    const box = () => screen.getByRole<HTMLInputElement>("checkbox", { name: "Chats through the server" });
    expect(box().checked).toBe(true);
    expect(screen.getByText("The channel for the chats is open.")).toBeTruthy();
    await fireEvent.click(box());
    await settle();
    expect(actions("set_remote_chats")).toEqual([{ action: "set_remote_chats", value: false }]);
    expect(box().checked).toBe(false);
    expect(screen.queryByText("The channel for the chats is open.")).toBeNull();
  });

  test.each<[NonNullable<NodeLink["chats"]>, RegExp]>([
    [{ state: "proxy" }, /proxy_set_header Upgrade \$http_upgrade/],
    [{ state: "old_server" }, /older Takt without chats/],
    [{ state: "error", error: "refused" }, /did not open: refused/],
  ])("the channel for the chats: %o", async (chats, text) => {
    await open({}, { state: linked({ status: "approved", state: "connected", chats }) });
    expect(screen.getByText(text)).toBeTruthy();
  });

  test("the typed address survives a snapshot and another language", async () => {
    const panel = await open();
    const input = address()!;
    await type(input, "https://hub");
    await nextState(panel);
    setLang("ru");
    await settle();
    expect(field("Адрес сервера")).toBe(input);
    expect(input.value).toBe("https://hub");
  });
});

describe("the opencode key", () => {
  const key = () => screen.queryByLabelText<HTMLInputElement>("opencode Go key");
  const save = () => press("Save", card("Limits"));

  test("is sent once and is nowhere afterwards", async () => {
    const panel = await open();
    await press("Change key");
    expect(key()!.type).toBe("password");
    expect(document.activeElement).toBe(key());
    await type(key()!, " secret-1 ");
    await save();
    expect(actions("set_opencode_key")).toEqual([{ action: "set_opencode_key", value: "secret-1" }]);
    expect(toasts.text).toBe("opencode key saved");
    expect(key()).toBeNull();
    expect(JSON.stringify([panel.store.state, { ...localStorage }])).not.toContain("secret-1");
    await press("Change key");
    expect(key()!.value).toBe("");
  });

  test("an empty value is not sent: it would delete the key", async () => {
    await open();
    await press("Change key");
    await type(key()!, "   ");
    await save();
    expect(actions("set_opencode_key")).toEqual([]);
    expect(key()).toBeTruthy();
  });

  test("a refusal keeps what was typed; Cancel and Escape clear it", async () => {
    await open({ set_opencode_key: refuse("the key is wrong") });
    await press("Change key");
    await type(key()!, "secret-2");
    await save();
    expect(toasts.text).toBe("Failed: the key is wrong");
    expect(key()!.value).toBe("secret-2");
    await press("Cancel", card("Limits"));
    await press("Change key");
    expect(key()!.value).toBe("");
    await type(key()!, "secret-3");
    await fireEvent.keyDown(key()!, { key: "Escape" });
    await settle();
    expect(key()).toBeNull();
    expect(document.activeElement).toBe(button("Change key"));
  });

  test("the typed key survives a snapshot and another tab", async () => {
    const panel = await open();
    await press("Change key");
    const input = key()!;
    await type(input, "secret-4");
    await nextState(panel);
    panel.ui.tab = "tasks";
    await settle();
    panel.ui.tab = "settings";
    await settle();
    expect(key()).toBe(input);
    expect(input.value).toBe("secret-4");
  });
});

describe("version", () => {
  const release = { update: true, latest: "2.0.0", latest_url: "https://example.com/2.0.0" };

  test("checks by itself once, also when the tab opens again", async () => {
    const panel = await open({ check_update: () => release });
    expect(button("Update")).toBeTruthy();
    expect(screen.getByRole("link", { name: "What's new" }).getAttribute("href")).toBe(release.latest_url);
    panel.ui.tab = "tasks";
    await settle();
    panel.ui.tab = "settings";
    await settle();
    expect(actions("check_update")).toHaveLength(1);
  });

  test("another channel during a check: that answer is dropped and a new check runs", async () => {
    const first = later<object>();
    let checks = 0;
    await open({ check_update: () => (checks++ ? { update: false } : first.answer()) });
    await fireEvent.click(screen.getByRole("radio", { name: /Latest/ }));
    await settle();
    expect(checks).toBe(1);
    await first.give(release);
    expect(checks).toBe(2);
    expect(screen.queryByRole("button", { name: "Update" })).toBeNull();
    expect(screen.getByText("· up to date")).toBeTruthy();
  });

  test("an update tells the new version, a failed one keeps the button", async () => {
    let works = false;
    await open({ check_update: () => release, update_app: () => (works ? { output: "done" } : json({ error: "no rights" }, 500)) });
    await press("Update");
    expect(within(card("Version")).getByText("no rights")).toBeTruthy();
    works = true;
    await press("Update");
    expect(within(card("Version")).getByRole("status").textContent).toMatch(/^\s*Updated to 2\.0\.0\.[^]*done/);
    expect(screen.queryByRole("button", { name: "Update" })).toBeNull();
  });

  test("the progress of an update shows until the new version answers", async () => {
    const info = answer("version") as { build: string };
    let version: object | null = info;
    const updating = { version: "2.0.0", percent: 0, size: 200_000_000 };
    const started = later<object>();
    await open({ check_update: () => release, update_app: started.answer }, { routes: { "GET /api/version": () => (version ? { version } : json({}, 502)), "GET /api/settings": () => json({}, 502) } });
    await press("Update");
    // the service still looks for the files: it has not answered
    expect(screen.getByRole("progressbar").getAttribute("aria-valuenow")).toBeNull();
    expect(card("Version").textContent).toContain("Looking for the files of the update");
    await started.give({ updating });
    expect(screen.getByRole("progressbar").getAttribute("aria-valuenow")).toBe("0");
    version = { ...info, updating: { ...updating, percent: 40 } };
    await settle(1100);
    expect(screen.getByRole("progressbar").getAttribute("aria-valuenow")).toBe("40");
    expect(card("Version").textContent).toContain("Downloading 2.0.0: 80 of 200 MB");
    version = { ...info, updating: { ...updating, preparing: true } }; // the file of the new package does not grow yet
    await settle(1100);
    expect(screen.getByRole("progressbar").getAttribute("aria-valuenow")).toBeNull();
    expect(card("Version").textContent).toContain("Putting 2.0.0 together from the downloaded changes…");
    version = { ...info, updating: { ...updating, preparing: true, percent: 60 } };
    await settle(1100);
    expect(screen.getByRole("progressbar").getAttribute("aria-valuenow")).toBe("60");
    expect(card("Version").textContent).toContain("changes: 60%");
    version = null; // the service has stopped
    await settle(1100);
    expect(card("Version").textContent).toContain("Installing");
    version = { ...info, build: "2.0.0" };
    await settle(1100);
    expect(screen.queryByRole("progressbar")).toBeNull();
    expect(card("Version").textContent).toContain("Updated to 2.0.0");
  });

  test("the time left is counted for each step of an update", async () => {
    const info = answer("version") as object;
    const updating = { version: "2.0.0", percent: 0, size: 200_000_000 };
    let version: object = { ...info, updating };
    await open({}, { routes: { "GET /api/version": () => ({ version }) } });
    await settle(300_000);
    version = { ...info, updating: { ...updating, percent: 1 } };
    await settle(300_000);
    version = { ...info, updating: { ...updating, percent: 11 } };
    await settle(1100);
    expect(card("Version").textContent).toMatch(/~\d+ min left/);
    version = { ...info, updating: { ...updating, preparing: true, percent: 50 } };
    await settle(1100);
    expect(card("Version").textContent).toContain("changes: 50%");
    expect(card("Version").textContent).not.toContain("left"); // nothing of this step was seen yet
    version = { ...info, updating: { ...updating, preparing: true, percent: 60 } };
    await settle(1100);
    expect(card("Version").textContent).toContain("less than a minute"); // the slow download does not count
  });

  test("a page that opens during an update follows it and tells its error", async () => {
    const info = answer("version") as object;
    const updating = { version: "2.0.0", percent: 10, size: 1000 };
    let version: object = { ...info, updating };
    await open({}, { routes: { "GET /api/version": () => ({ version }) } });
    expect(screen.getByRole("progressbar")).toBeTruthy();
    expect(card("Version").textContent).toContain("New version 2.0.0");
    expect(actions("check_update")).toEqual([]);
    version = { ...info, updating: { ...updating, error: "no space" } };
    await settle(1100);
    expect(screen.queryByRole("progressbar")).toBeNull();
    expect(screen.getByText("no space")).toBeTruthy();
  });

  test("without its own route a project gives the version; the reason against an update is said", async () => {
    const info = { build: "1.2.3", release_url: null, can_update: false, reason: "installed from a package" };
    await open({}, { routes: { "GET /api/version": () => json({}, 404), "GET /api/settings": ({ url }) => (url.endsWith("project=analytics") ? { version: info } : json({}, 404)) } });
    expect(card("Version").textContent).toContain("Takt 1.2.3");
    expect(screen.getByText("Update check unavailable: installed from a package")).toBeTruthy();
    expect(within(card("Version")).queryByRole("button", { name: "Check for updates" })).toBeNull();
    expect(actions("check_update")).toEqual([]);
  });
});

describe("the list of sections", () => {
  const item = (name: string) => within(screen.getByRole("navigation")).getByRole("button", { name: new RegExp(`^${name}`) });

  // jsdom has no layout and no animations
  let lights: { card: string; cancelled: boolean }[];
  let scrolled: Element[];
  beforeEach(() => {
    [lights, scrolled] = [[], []];
    const running = new Map<Element, Animation[]>();
    Element.prototype.scrollIntoView = function () { scrolled.push(this); };
    Element.prototype.getAnimations = function () { return running.get(this) ?? []; };
    Element.prototype.animate = function (this: Element) {
      const light = { card: this.querySelector("h2")!.textContent!, cancelled: false };
      lights.push(light);
      const animation = { cancel: () => (light.cancelled = true) } as unknown as Animation;
      running.set(this, [animation]);
      return animation;
    };
  });

  test("a press scrolls to the card, moves the focus to it and lights it up; a second press starts the light again", async () => {
    await open();
    expect(lights).toEqual([]);
    await fireEvent.click(item("Limits"));
    expect(scrolled).toEqual([card("Limits")]);
    expect(document.activeElement!.textContent).toBe("Limits");
    expect(item("Limits").getAttribute("aria-current")).toBe("true");
    await fireEvent.click(item("Limits"));
    expect(lights).toEqual([{ card: "Limits", cancelled: true }, { card: "Limits", cancelled: false }]);
  });

  test("a section is new until its first press, also after a reload", async () => {
    await open();
    expect(item("Tools").textContent).toContain("new");
    expect(within(card("Tools")).getByText("new")).toBeTruthy();
    await fireEvent.click(item("Tools"));
    await settle();
    const seen = () => {
      expect(item("Tools").textContent).toBe("Tools");
      expect(within(card("Tools")).queryByText("new")).toBeNull();
      expect(item("Limits").textContent).toContain("new");
    };
    seen();
    cleanup();
    await open();
    seen();
  });

  const currentItems = () => within(screen.getByRole("navigation")).getAllByRole("button").filter((one) => one.getAttribute("aria-current") === "true").map((one) => one.textContent);

  test("scrolling updates the current section, reaches the last card, and keeps a clicked item until the user scrolls", async () => {
    await open();
    const doc = document.documentElement;
    let scrollTop = 0;
    Object.defineProperties(doc, {
      scrollHeight: { configurable: true, get: () => 1600 },
      clientHeight: { configurable: true, get: () => 400 },
      scrollTop: { configurable: true, get: () => scrollTop, set: (value: number) => (scrollTop = value) },
    });
    try {
      const tops: [string, number][] = [
        ["General", 60], ["Version", 350], ["Tools", 700], ["Plugins", 1000],
        ["Project defaults", 1200], ["Takt server", 1320], ["Session console", 1440], ["Limits", 1520],
      ];
      for (const [name, top] of tops) card(name).getBoundingClientRect = () => ({ top: top - scrollTop }) as DOMRect;
      card("Version").style.scrollMarginTop = "32px";
      const scroll = async (top: number) => { scrollTop = top; await fireEvent.scroll(window); await settle(); };

      expect(currentItems()).toEqual(["General"]);
      await scroll(318); // Version lands at its 32 px scroll-margin-top
      expect(currentItems()).toEqual(["Version and updates"]);
      await scroll(700);
      expect(currentItems()).toEqual(["Toolsnew"]); // scrolling does not dismiss the "new" badge
      await scroll(1200); // bottom of page: short trailing card gets its turn
      expect(currentItems()).toEqual(["Limitsnew"]);

      // A click holds the picked section across programmatic scroll events until user input.
      await fireEvent.click(item("General"));
      await scroll(700);
      expect(currentItems()).toEqual(["General"]);
      await fireEvent.wheel(window);
      await scroll(710);
      expect(currentItems()).toEqual(["Toolsnew"]);
    } finally {
      delete (doc as { scrollHeight?: number }).scrollHeight;
      delete (doc as { clientHeight?: number }).clientHeight;
      delete (doc as { scrollTop?: number }).scrollTop;
    }
  });

  test("tracks a scrollable ancestor and syncs when returning to the settings tab", async () => {
    const panel = await open({}, { tab: "tasks" });
    const box = document.querySelector<HTMLElement>(".page")!.parentElement!;
    box.style.overflowY = "auto";
    let scrollTop = 700;
    Object.defineProperties(box, {
      scrollHeight: { configurable: true, get: () => 1600 },
      clientHeight: { configurable: true, get: () => 400 },
      scrollTop: { configurable: true, get: () => scrollTop, set: (value: number) => (scrollTop = value) },
    });
    box.getBoundingClientRect = () => ({ top: 48 }) as DOMRect;
    const tops: [string, number][] = [
      ["General", 108], ["Version", 398], ["Tools", 748], ["Plugins", 1048],
      ["Project defaults", 1248], ["Takt server", 1368], ["Session console", 1488], ["Limits", 1568],
    ];
    for (const [name, top] of tops) card(name).getBoundingClientRect = () => ({ top: top - scrollTop }) as DOMRect;
    const scroll = async (top: number) => { scrollTop = top; await fireEvent.scroll(box); await settle(); };

    // Opening the tab syncs immediately to the ancestor's current scroll position.
    panel.ui.tab = "settings";
    await settle();
    expect(currentItems()).toEqual(["Toolsnew"]);

    // Leaving releases a held click, so returning at scrollTop = 0 highlights the first section.
    await fireEvent.click(item("Limits"));
    expect(currentItems()).toEqual(["Limits"]);
    panel.ui.tab = "tasks";
    await settle();
    scrollTop = 0;
    await fireEvent.scroll(box);
    await settle();
    panel.ui.tab = "settings";
    await settle();
    expect(currentItems()).toEqual(["General"]);

    // Opening a specific section from another tab keeps it highlighted across programmatic scroll.
    panel.ui.tab = "tasks";
    await settle();
    panel.ui.openSettings("plugins");
    await settle();
    await scroll(350);
    expect(currentItems()).toEqual(["Plugins"]);

    // While on another tab, ancestor scrolls are ignored; returning syncs to the new position.
    panel.ui.tab = "tasks";
    await settle();
    await scroll(1200);
    expect(currentItems()).toEqual(["Plugins"]);
    panel.ui.tab = "settings";
    await settle();
    expect(currentItems()).toEqual(["Limits"]);
  });
});

test("the server shows only the notifications of the device and the version, and sends no action", async () => {
  const info = { build: "1.2.3", release_url: null, can_update: true };
  const panel = await open({}, { mode: "server", routes: { "GET /api/settings": () => ({ version: info }) } });
  window.dispatchEvent(new Event("focus"));
  await nextState(panel);
  expect(screen.getAllByRole("region")).toHaveLength(2);
  expect(screen.queryByText(/on this computer/)).toBeNull();
  expect(button("Turn on notifications", card("Notifications"))).toBeTruthy();
  expect(card("Version").textContent).toContain("Takt 1.2.3");
  expect(within(card("Version")).queryAllByRole("button")).toEqual([]);
  expect(within(card("Version")).queryAllByRole("radio")).toEqual([]);
  expect(sent).toEqual([]);
});
