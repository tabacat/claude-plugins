// The values of the project settings window: what the file has, and what the user changed. The service describes the options.
import { toastError } from "../../kit/toast.svelte.ts";
import { ApiError, isSilent } from "../../lib/api.ts";
import { pl, plRu, T } from "../../lib/lang.svelte.ts";
import { perPanel, type Panel } from "../../lib/panel.svelte.ts";
import type { AnyActionRequest } from "../../lib/types.ts";
import type { ToolsAnswer } from "../settings/index.ts";
import { canonical, newFolder } from "./folders.ts";
import { effortsOf, modelLabel, modelsOf, roleParts, toolName } from "./roles.ts";
import type { ConfigAnswer, ConfigField, Control, Folder } from "./types.ts";

const RELOAD_MS = 300;
const FOLDERS = "folders";

/** `set`: the option is in the file; else the built-in default applies. */
interface Value {
  value: unknown;
  set: boolean;
}
type Values = Record<string, Value>;

/** The form of a folder: `at` is its place in the list, null for a new one. */
export interface FolderForm {
  at: number | null;
  folder: Folder;
}

const same = (a: unknown, b: unknown): boolean => JSON.stringify(a ?? null) === JSON.stringify(b ?? null);
export const keysOf = (field: ConfigField): string[] => field.controls.map(({ key }) => key);
export const optionCount = (count: number): string => T(`${count} ${plRu(count, "опция", "опции", "опций")}`, `${count} ${pl(count, "option", "options")}`);
/** An empty list of folders is the same as no option. */
const folderValue = (value: unknown): Value => {
  const list = Array.isArray(value) ? value : [];
  return { value: list.length ? list : null, set: list.length > 0 };
};

export class Config {
  /** The last answer of the service: texts, options, lists of models. */
  answer = $state.raw<ConfigAnswer | null>(null);
  /** Why there is no answer. */
  error = $state("");
  /** Why the service refused an option. */
  refusals = $state.raw<Record<string, string>>({});
  outcome = $state.raw<{ kind: "saved" } | { kind: "refused"; message: string } | null>(null);
  saving = $state(false);
  /** Typed into the field of a list, but not added yet. */
  readonly typed = $state<Record<string, string>>({});
  folderForm = $state<FolderForm | null>(null);

  #draft = $state.raw<Values>({});
  readonly #saved = $derived<Values>(Object.fromEntries((this.answer?.options ?? []).map(({ key, value, is_set }) =>
    [key, key === FOLDERS ? folderValue(Array.isArray(value) ? value.map(canonical) : null) : { value, set: is_set }])));
  readonly #defaults = $derived(Object.fromEntries((this.answer?.options ?? []).map((option) => [option.key, option.default])));
  /** The options that "Save" sends. */
  readonly changed = $derived(Object.keys(this.#draft).filter((key) => {
    const [now, saved] = [this.#draft[key]!, this.#saved[key]];
    return saved && (now.set !== saved.set || !same(now.value, saved.value));
  }));

  readonly #panel: Panel;
  readonly project: string | null;
  #save: Promise<void> = Promise.resolve();
  #loads = 0;
  #lists = 0;
  #closed = false;

  constructor(panel: Panel, project: string | null) {
    this.#panel = panel;
    this.project = project;
  }

  value = (key: string): unknown => (this.#draft[key] ?? this.#saved[key])?.value;
  default = (key: string): unknown => this.#defaults[key];
  isDefault = (key: string): boolean => same(this.value(key), this.default(key));

  #change(values: Values): void {
    this.#draft = { ...this.#draft, ...values };
    this.refusals = Object.fromEntries(Object.entries(this.refusals).filter(([key]) => !(key in values)));
    this.outcome = null;
  }

  /** A default that was not in the file does not go there. */
  set(key: string, value: unknown): void {
    this.#change({ [key]: { value, set: !!this.#saved[key]?.set || !same(value, this.default(key)) } });
  }

  reset(field: ConfigField): void {
    this.#change(Object.fromEntries(keysOf(field).map((key) => [key, { value: this.default(key), set: false }])));
  }

  undo(): void {
    this.#draft = {};
    this.refusals = {};
    this.outcome = null;
    this.folderForm = null;
  }

  // ---------- roles ----------
  /** The tool of the role that a model or an effort belongs to. */
  tool = ({ tool_key }: Control): string => String((tool_key && this.value(tool_key)) || "claude");
  defaultTool = ({ tool_key }: Control): string => String((tool_key && this.default(tool_key)) || "claude");

  /** Models and efforts of another tool mean nothing to this one. */
  setTool(field: ConfigField, id: string): void {
    const { tool, model, effort } = roleParts(field);
    if (tool) this.set(tool.key, id);
    if (model) this.set(model.key, modelsOf(this.answer!, id)[0]?.value ?? "");
    if (effort) this.set(effort.key, "");
  }

  // ---------- folders ----------
  get folders(): Folder[] {
    return (this.value(FOLDERS) as Folder[] | null) ?? [];
  }

  editFolder(at: number | null): void {
    const folder = at === null ? undefined : this.folders[at];
    this.folderForm = { at: folder ? at : null, folder: folder ? { ...folder, roles: [...folder.roles] } : newFolder() };
  }

  detachFolder(at: number): void {
    this.#change({ [FOLDERS]: folderValue(this.folders.filter((_, index) => index !== at)) });
    const form = this.folderForm;
    if (!form || form.at === null || form.at < at) return;
    if (form.at === at) this.folderForm = null;
    else form.at--;
  }

  acceptFolder(): void {
    const { at, folder } = this.folderForm!;
    const list = [...this.folders];
    list[at !== null && at < list.length ? at : list.length] = canonical(folder);
    this.#change({ [FOLDERS]: folderValue(list) });
    this.folderForm = null;
  }

  // ---------- texts of the defaults ----------
  #text(control: Control, value: unknown): string {
    const nothing = T("пусто", "empty");
    switch (control.kind) {
      case "seg": return control.choices?.find((choice) => same(choice.value, value))?.label ?? String(value);
      case "bool": return value ? T("включено", "on") : T("выключено", "off");
      case "num": return control.unit ? `${value} ${control.unit}` : String(value);
      case "list": {
        const count = Array.isArray(value) ? value.length : 0;
        return count ? T(`${count} ${plRu(count, "строка", "строки", "строк")}`, `${count} ${pl(count, "line", "lines")}`) : nothing;
      }
      default: return String(value ?? "") || nothing;
    }
  }

  defaultText(field: ConfigField): string {
    if (field.kind !== "role") return field.controls.map((control) => this.#text(control, this.default(control.key))).join(" · ");
    const config = this.answer!;
    const { model, effort } = roleParts(field);
    const id = model ? this.defaultTool(model) : "claude";
    const name = model && this.default(model.key) ? modelLabel(config, id, String(this.default(model.key))) : T("модель по умолчанию", "default model");
    const level = effort && effortsOf(config, id) && "effort " + (this.default(effort.key) || T("по умолчанию", "default"));
    return [toolName(config, id), name, level].filter(Boolean).join(" · ");
  }

  // ---------- requests ----------
  #request(what: "get" | "set", value?: object): AnyActionRequest {
    const { project } = this;
    return project === null ? { action: `${what}_default_config`, ...(value && { value }) } : { action: `${what}_project_config`, project, ...(value && { value }) };
  }

  /** Also after a change of the language. The changes of the user stay. */
  readonly load = async (): Promise<void> => {
    const load = ++this.#loads;
    await this.#save; // else the answer can be older than it
    try {
      // The options come at once; the lists of models that the service must ask the tools for come later.
      const answer = await this.#panel.api.action<ConfigAnswer>(this.#request("get", { cached: true }));
      if (load !== this.#loads || this.#closed) return;
      this.error = "";
      this.#take(answer);
    } catch (error) {
      if (load !== this.#loads || this.#closed) return;
      const message = isSilent(error) ? "" : T("Не удалось загрузить настройки: ", "Could not load settings: ") + (error as Error).message;
      if (!this.answer) this.error = message;
      else if (message) toastError(message);
    }
  };

  #take(answer: ConfigAnswer): void {
    this.answer = answer;
    const lists = ++this.#lists;
    /** The two lists come in any order; those of an older answer are dropped. */
    const add = (models: ConfigAnswer["models"]) => {
      if (lists === this.#lists && !this.#closed) this.answer = { ...this.answer!, models: { ...this.answer!.models, ...models } };
    };
    void this.#loadModels(answer, add);
    void this.#loadTools(answer, add);
  }

  /** The service has no list of opencode yet, or an old one. */
  async #loadModels(answer: ConfigAnswer, add: (models: ConfigAnswer["models"]) => void): Promise<void> {
    if (!answer.models?.loading) return;
    try {
      const { models } = await this.#panel.api.action<ConfigAnswer>(this.#request("get"));
      add({ opencode: models?.opencode, opencode_error: models?.opencode_error, loading: false });
    } catch (error) {
      add({ opencode_error: (error as Error).message, loading: false });
    }
  }

  /** The service has not looked for the tools yet, or long ago. The server does not know this action. */
  async #loadTools(answer: ConfigAnswer, add: (models: ConfigAnswer["models"]) => void): Promise<void> {
    if (this.#panel.server || !(answer.models?.tools_old || answer.models?.tools?.length === 0)) return;
    try {
      const { tools } = await this.#panel.api.action<ToolsAnswer>({ action: "get_tools" });
      if (Array.isArray(tools)) add({ tools });
    } catch {
      // The rows show the saved tool as a text, or the tools of the last look.
    }
  }

  /** opencode lists its models: another one can be a mistake. */
  get doubtfulModel(): string | null {
    const model = this.changed.includes("reviewer_model") ? String(this.value("reviewer_model") ?? "") : "";
    const list = this.answer?.models?.opencode ?? [];
    return model && (this.value("reviewer_tool") ?? "opencode") === "opencode" && list.length && !list.includes(model) ? model : null;
  }

  /** The result is in `outcome` and `refusals`. */
  save(): Promise<void> {
    if (this.saving || !this.changed.length) return this.#save;
    return (this.#save = this.#send());
  }

  async #send(): Promise<void> {
    const values = this.#draft;
    const keys = this.changed;
    const set = Object.fromEntries(keys.filter((key) => values[key]!.set).map((key) => [key, values[key]!.value]));
    const reset = keys.filter((key) => !values[key]!.set);
    this.saving = true;
    this.#loads++; // an answer on its way is older than this save
    try {
      const answer = await this.#panel.api.action<ConfigAnswer>(this.#request("set", { set, reset }));
      if (this.#closed) return;
      // What the user changed meanwhile stays a change.
      this.#draft = Object.fromEntries(Object.entries(this.#draft).filter(([key, value]) => value !== values[key]));
      this.refusals = {};
      this.outcome = { kind: "saved" };
      this.#take(answer);
      setTimeout(this.#panel.store.load, RELOAD_MS);
    } catch (error) {
      if (this.#closed) return;
      const message = isSilent(error) ? "" : (error as Error).message;
      this.refusals = (error instanceof ApiError && error.data.fields) || {};
      this.outcome = { kind: "refused", message: message.charAt(0).toUpperCase() + message.slice(1) };
    } finally {
      this.saving = false;
    }
  }

  /** Later answers are for nobody. */
  close(): void {
    this.#closed = true;
  }
}

class Opened {
  /** Null: the window is closed. */
  window = $state.raw<{ project: string | null } | null>(null);
}

export const opened = perPanel(() => new Opened());
