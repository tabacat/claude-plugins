// The agent CLIs that aiflow starts sessions with. The card and the wizard of the first run share this list.
import { SvelteMap, SvelteSet } from "svelte/reactivity";
import { toast, toastError } from "../../kit/toast.svelte.ts";
import { ApiError, isSilent, type Api } from "../../lib/api.ts";
import { T } from "../../lib/lang.svelte.ts";
import { perPanel } from "../../lib/panel.svelte.ts";
import type { AnyActionRequest } from "../../lib/types.ts";
import type { Tool, ToolsAnswer } from "./types.ts";

export interface NewTool {
  name: string;
  run: string;
  models: string;
  resume: string;
  session_re: string;
}

/** What goes on, or has happened, with the aiflow plugin of a tool. */
export type PluginNews = { kind: "busy" } | { kind: "installed" | "updated"; output: string } | { kind: "error"; message: string };

const message = (error: unknown): string => (error as Error).message;

export class Tools {
  list = $state.raw<Tool[] | null>(null);
  /** Why there is no list. */
  error = $state("");
  readonly checking = new SvelteSet<string>();
  readonly plugins = new SvelteMap<string, PluginNews>();

  readonly #api: Api;
  #loading: Promise<ToolsAnswer> | null = null;
  /** The user went to a terminal to sign in there. */
  #signingIn = "";

  constructor(api: Api) {
    this.#api = api;
  }

  async #ask(request: AnyActionRequest): Promise<ToolsAnswer> {
    const answer = await this.#api.action<ToolsAnswer>(request);
    if (Array.isArray(answer.tools)) {
      this.list = answer.tools;
      this.error = "";
    }
    return answer;
  }

  /** Two askers at the same moment get one answer. */
  get(): Promise<ToolsAnswer> {
    this.#loading ??= this.#ask({ action: "get_tools", refresh: false }).finally(() => (this.#loading = null));
    return this.#loading;
  }

  readonly load = async (): Promise<void> => {
    try {
      await this.get();
    } catch (error) {
      if (!isSilent(error) && !this.list) this.error = T("Не удалось проверить инструменты: ", "Could not check the tools: ") + message(error);
    }
  };

  /** `id`: its row shows that a check goes on. */
  async #run(request: AnyActionRequest, id?: string): Promise<void> {
    if (id) this.checking.add(id);
    try {
      await this.#ask(request);
    } catch (error) {
      if (!isSilent(error)) toastError(message(error));
    } finally {
      if (id) this.checking.delete(id);
    }
  }

  readonly check = (id: string): Promise<void> => this.#run({ action: "check_tool", id }, id);
  readonly refreshModels = (id: string): Promise<void> => this.#run({ action: "refresh_tool_models", id }, id);
  readonly enable = (id: string, enabled: boolean): Promise<void> => this.#run({ action: "set_tool", id, enabled });
  readonly remove = (id: string): Promise<void> => this.#run({ action: "remove_tool", id });

  async signIn({ id, name }: Tool): Promise<void> {
    try {
      await this.#api.action({ action: "tool_login", id });
      this.#signingIn = id;
      toast(T(`Открыл терминал входа ${name}`, `Opened the sign-in terminal of ${name}`));
    } catch (error) {
      if (!isSilent(error)) toastError(message(error));
    }
  }

  /** The user is back from the terminal. */
  readonly focused = (): void => {
    const id = this.#signingIn;
    this.#signingIn = "";
    if (id) void this.check(id);
  };

  async installPlugin(id: string, update: boolean): Promise<void> {
    if (this.plugins.get(id)?.kind === "busy") return;
    this.plugins.set(id, { kind: "busy" });
    try {
      const { output } = await this.#api.action<{ output?: string }>({ action: update ? "update_plugin" : "install_plugin", harness: id === "claude" ? "claude-code" : id });
      this.plugins.set(id, { kind: update ? "updated" : "installed", output: output ?? "" });
    } catch (error) {
      if (isSilent(error)) this.plugins.delete(id);
      else this.plugins.set(id, { kind: "error", message: message(error) });
      return;
    }
    await this.check(id); // for its new version
  }

  /** Null: the tool is in the list. */
  async add(tool: NewTool): Promise<{ message: string; field: string | undefined } | null> {
    try {
      await this.#ask({ action: "add_tool", ...tool });
      return null;
    } catch (error) {
      return { message: isSilent(error) ? "" : message(error), field: error instanceof ApiError ? error.data.field : undefined };
    }
  }

  /** The wizard is done. Without `enable` the tools keep their defaults. */
  async finishSetup(enable?: string[]): Promise<void> {
    await this.#ask({ action: "finish_tools_setup", ...(enable && { enable }) });
  }
}

export const tools = perPanel(({ api }) => new Tools(api));
