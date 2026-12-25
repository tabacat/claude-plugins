// The actions of the settings page and of the window of the project settings, as a service without real files answers them.
import type { ToolsAnswer } from "../sections/settings/types.ts";
import { answer, fakeActions, type Routes } from "./index.ts";

type Handlers = Parameters<typeof fakeActions>[0];

export const settingsRoutes = (handlers: Handlers = {}, sent?: Record<string, unknown>[]): Routes => ({
  "GET /api/version": () => ({ version: answer("version") }),
  // the server has no /api/version: there a project gives it
  "GET /api/settings": () => ({ version: answer("version") }),
  ...fakeActions({ ...settingsActions(), ...handlers }, sent),
});

/** Every change is accepted and shown in the next answer. */
export function settingsActions(): Handlers {
  const machine: Record<string, unknown> = { ...answer("machine") };
  const set = (key: string) => ({ value }: Record<string, unknown>) => ((machine[key] = value), { ok: true });
  let tools = answer("tools") as ToolsAnswer;
  const change = (id: unknown, changes: object) => (tools = { ...tools, tools: tools.tools.map((tool) => (tool.id === id ? { ...tool, ...changes } : tool)) });
  return {
    get_machine_settings: () => machine,
    ...Object.fromEntries(["tick_seconds", "update_channel", "session_open", "console_keep_tabs", "console_close_finished", "limits_warn_percent", "limits_pace_notify", "claude_usage_poll", "limits_on_exhausted"].map((key) => [`set_${key}`, set(key)])),
    set_limits_approval: ({ provider, window, percent }) => {
      const all = machine.limits_approval as Record<string, Record<string, unknown>> | undefined;
      machine.limits_approval = { ...all, [String(provider)]: { ...all?.[String(provider)], [String(window)]: percent } };
      return { ok: true };
    },
    set_ui_port: ({ value }) => ((machine.ui_port = value), { ui_port: value }),
    set_opencode_key: () => ((machine.opencode_key_set = true), { ok: true }),
    set_lang: ({ value }) => ({ lang: value }),
    check_update: () => ({ update: true, latest: "9.9.9", latest_url: "https://example.com/releases/9.9.9" }),
    update_app: () => ({ output: "" }),
    node_join: () => ({ status: "pending" }),
    node_leave: () => ({ ok: true }),
    get_tools: () => tools,
    check_tool: () => tools,
    refresh_tool_models: () => tools,
    set_tool: ({ id, enabled }) => change(id, { enabled, state: enabled ? "ok" : "off" }),
    add_tool: ({ name, run }) => (tools = { ...tools, tools: [...tools.tools, {
      id: String(name), name: String(name), abbr: String(name).slice(0, 2), custom: true, enabled: true, state: "ok", why: "", run: String(run), models: [], session: false, used_by: [],
    }] }),
    remove_tool:({ id }) => (tools = { ...tools, tools: tools.tools.filter((tool) => tool.id !== id) }),
    tool_login: () => ({ ok: true }),
    install_plugin: () => ({ output: "" }),
    update_plugin: () => ({ output: "" }),
    finish_tools_setup: () => (tools = { ...tools, setup_done: true }),
    get_project_config: () => answer("projectConfig"),
    get_default_config: () => answer("defaultConfig"),
    set_project_config: () => answer("projectConfig"),
    set_default_config: () => answer("defaultConfig"),
    open_attached_folder: () => ({ ok: true }),
  };
}
