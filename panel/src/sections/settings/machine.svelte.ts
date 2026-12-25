// The settings of the whole service on this computer. A change is saved at once.
import { toastFailure, isSilent, type Api } from "../../lib/api.ts";
import { T } from "../../lib/lang.svelte.ts";
import { perPanel } from "../../lib/panel.svelte.ts";
import type { AnyActionRequest } from "../../lib/types.ts";
import type { LimitsApproval, MachineSettings } from "./types.ts";

const MOVE_MS = 15_000;
const PROBE_MS = 1_500;
const PROBE_EVERY_MS = 1_000;

/** The options that a change shows at once. */
type Option = Exclude<keyof MachineSettings, "ui_port" | "opencode_key_set">;

/** The thresholds with this one changed; without one that is off. */
function withThreshold(all: LimitsApproval | undefined, provider: string, window: string, percent: number | null): LimitsApproval {
  const { [window]: _, ...others } = all?.[provider] ?? {};
  return { ...all, [provider]: percent === null ? others : { ...others, [window]: percent } };
}

/** Does a panel answer at `url`? Only an image: the CSP of this page allows nothing else from another port. */
function probe(url: string): Promise<boolean> {
  return new Promise((resolve) => {
    const image = new Image();
    const timer = setTimeout(() => {
      image.src = "";
      resolve(false);
    }, PROBE_MS);
    const end = (found: boolean) => () => {
      clearTimeout(timer);
      resolve(found);
    };
    image.onload = end(true);
    image.onerror = end(false);
    image.src = `${url}icon-192.png?t=${Date.now()}`;
  });
}

export class Machine {
  /** What the service has. */
  #saved = $state.raw<MachineSettings | null>(null);
  /** Chosen, but the service has not answered yet. */
  #sent = $state.raw<Partial<MachineSettings>>({});
  readonly values = $derived(this.#saved && { ...this.#saved, ...this.#sent });
  /** Why there are no values. */
  error = $state("");
  /** The panel moves to another port. `late`: it does not answer there. */
  move = $state.raw<{ url: string; late: boolean } | null>(null);

  readonly #api: Api;
  #loading = false;
  /** One change after another: the last one wins at the service too. */
  #queue: Promise<unknown> = Promise.resolve();
  #saves = 0;
  /** The last change of each option. */
  readonly #turns: Partial<Record<Option, number>> = {};

  constructor(api: Api) {
    this.#api = api;
  }

  readonly load = async (): Promise<void> => {
    if (this.#loading) return;
    this.#loading = true;
    const saves = this.#saves;
    try {
      const values = await this.#api.action<MachineSettings>({ action: "get_machine_settings" });
      if (saves === this.#saves) this.#saved = values; // else the answer can be older than a change
      this.error = "";
    } catch (error) {
      if (!this.#saved) this.error = isSilent(error) ? "" : T("Не удалось загрузить настройки: ", "Could not load settings: ") + (error as Error).message;
    } finally {
      this.#loading = false;
    }
  };

  /** Shows the new value, and the old one again after a refusal. True: it was changed. */
  async save<K extends Exclude<Option, "limits_approval">>(key: K, value: NonNullable<MachineSettings[K]>): Promise<boolean> {
    if (!this.values || this.values[key] === value) return false;
    return this.#change(key, value, { action: `set_${key}`, value }, () => value);
  }

  /** Null: off. Each window is its own change: a refusal of one keeps the others. */
  async saveThreshold(provider: string, window: string, percent: number | null): Promise<boolean> {
    if (!this.values) return false;
    const change = (all: LimitsApproval | undefined) => withThreshold(all, provider, window, percent);
    return this.#change("limits_approval", change(this.values.limits_approval), { action: "set_limits_approval", provider, window, percent },
      () => change(this.#saved?.limits_approval));
  }

  /** `kept`: the value after the answer of the service. */
  async #change<K extends Option>(key: K, value: MachineSettings[K], action: AnyActionRequest, kept: () => MachineSettings[K]): Promise<boolean> {
    this.#sent = { ...this.#sent, [key]: value };
    const turn = ++this.#saves;
    this.#turns[key] = turn;
    const request = this.#queue.then(() => this.#api.action(action));
    this.#queue = request.catch(() => undefined);
    try {
      await request;
      this.#keep({ [key]: kept() });
      return true;
    } catch (error) {
      toastFailure(error);
      return false;
    } finally {
      this.#saves++;
      // A newer choice of the same option waits for its own answer.
      if (this.#turns[key] === turn) this.#sent = Object.fromEntries(Object.entries(this.#sent).filter(([name]) => name !== key));
    }
  }

  readonly #keep = (values: Partial<MachineSettings>): void => {
    if (this.#saved) this.#saved = { ...this.#saved, ...values };
  };

  /** The service moves the panel without a restart, and this page follows it. */
  async setPort(port: number): Promise<void> {
    let url: string;
    try {
      const answer = await this.#api.action<{ ui_port: number; url?: string }>({ action: "set_ui_port", value: port });
      this.#keep({ ui_port: answer.ui_port });
      url = answer.url ?? "";
    } catch (error) {
      return toastFailure(error);
    }
    if (!url) return; // the panel is off
    this.move = { url, late: false };
    const until = Date.now() + MOVE_MS;
    while (Date.now() < until) {
      if (await probe(url)) return location.assign(url + location.hash);
      await new Promise((resolve) => setTimeout(resolve, PROBE_EVERY_MS));
    }
    this.move = { url, late: true };
  }

  /** True: the service has the key. The page does not keep it. */
  async setOpencodeKey(value: string): Promise<boolean> {
    try {
      await this.#api.action({ action: "set_opencode_key", value });
      this.#keep({ opencode_key_set: true });
      return true;
    } catch (error) {
      toastFailure(error);
      return false;
    }
  }
}

export const machine = perPanel(({ api }) => new Machine(api));
