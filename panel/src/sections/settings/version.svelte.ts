// The version of aiflow and its update.
import { isSilent } from "../../lib/api.ts";
import { perPanel, type Panel } from "../../lib/panel.svelte.ts";
import type { UpdateCheck, VersionInfo } from "./types.ts";

type Outcome = { kind: "checked" } | { kind: "updated"; version: string; output: string } | { kind: "error"; message: string };

export class Version {
  info = $state.raw<VersionInfo | null>(null);
  /** The version could not be found out. */
  failed = $state(false);
  busy = $state<"first check" | "check" | "update" | null>(null);
  /** A newer version. */
  found = $state.raw<{ version: string; url: string } | null>(null);
  outcome = $state.raw<Outcome | null>(null);
  checkedAt = $state(0);
  readonly canUpdate = $derived(this.info?.can_update === true);

  readonly #panel: Panel;
  #loading = false;
  #autoChecked = false;
  /** The channel has changed while a check runs: its answer is for the old one. */
  #again = false;

  constructor(panel: Panel) {
    this.#panel = panel;
  }

  /** Also after a change of the language: the service words the reason why it cannot update. */
  readonly load = async (): Promise<void> => {
    if (this.#loading) return;
    this.#loading = true;
    try {
      const info = await this.#ask();
      if (info) this.info = info;
      this.failed = !this.info;
    } finally {
      this.#loading = false;
    }
    if (this.canUpdate && !this.#autoChecked && !this.busy) {
      this.#autoChecked = true;
      void this.check("first check");
    }
  };

  async #ask(): Promise<VersionInfo | null> {
    const { api, server, store } = this.#panel;
    if (!server) {
      try {
        return (await api.get<{ version: VersionInfo }>("/api/version")).version;
      } catch {
        // A project knows it too.
      }
    }
    const project = store.state?.projects.find((project) => !project.error);
    if (!project) return null;
    try {
      const { version } = await api.get<{ version?: VersionInfo }>(`/api/settings?project=${encodeURIComponent(project.key)}`);
      return version ? { ...version, can_update: !server && version.can_update } : null;
    } catch {
      return null;
    }
  }

  async check(kind: "first check" | "check" = "check"): Promise<void> {
    this.busy = kind;
    try {
      const { update, latest, latest_url } = await this.#panel.api.action<UpdateCheck>({ action: "check_update" });
      if (!this.#again) {
        this.checkedAt = Date.now();
        this.outcome = { kind: "checked" };
        this.found = update && latest ? { version: latest, url: latest_url ?? "" } : null;
      }
    } catch (error) {
      if (!this.#again) this.outcome = isSilent(error) ? null : { kind: "error", message: (error as Error).message };
    }
    this.busy = null;
    if (!this.#again) return;
    this.#again = false;
    await this.check();
  }

  /** The version that was found can be from the other channel. */
  channelChanged(): void {
    if (!this.canUpdate || this.busy === "update") return;
    this.found = null;
    if (this.busy) this.#again = true;
    else void this.check();
  }

  async update(): Promise<void> {
    const version = this.found!.version;
    this.busy = "update";
    try {
      const { output } = await this.#panel.api.action<{ output?: string }>({ action: "update_app" });
      this.outcome = { kind: "updated", version, output: output ?? "" };
      this.found = null;
    } catch (error) {
      this.outcome = isSilent(error) ? null : { kind: "error", message: (error as Error).message };
    } finally {
      this.busy = null;
    }
  }
}

export const version = perPanel((panel) => new Version(panel));
