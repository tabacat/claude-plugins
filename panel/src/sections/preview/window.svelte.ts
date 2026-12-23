// /preview?project=…&task=…&name=…&path=…: a window that shows only the preview of one task. The panel finds it through the channel and sends
// the links of the chat here. When it closes, nothing opens in the panel.
import type { Panel } from "../../lib/panel.svelte.ts";
import { windowAddress } from "./address.ts";
import { openChannel } from "./channel.ts";
import { PreviewView } from "./view.svelte.ts";

export class PreviewWindow {
  readonly project: string;
  readonly task: string;
  readonly view: PreviewView;
  #name = $state<string | undefined>();
  readonly #panel: Panel;

  constructor(panel: Panel) {
    const query = new URLSearchParams(panel.preview ?? "");
    this.#panel = panel;
    this.project = query.get("project") ?? "";
    this.task = query.get("task") ?? "";
    this.#name = query.get("name") || undefined;
    this.view = new PreviewView(panel, () => ({ project: this.project, task: this.task, name: this.#name }), query.get("path") ?? "");
  }

  pick = (name: string): void => {
    this.#name = name;
  };

  start(): () => void {
    const { project, task, view } = this;
    const channel = openChannel(this.#panel.connections, (message) => {
      if (message.project !== project || message.task !== task) return;
      if (message.type === "show") {
        if (message.name) this.#name = message.name;
        if (view.page && message.path !== undefined) view.load(view.page, message.path);
        window.focus();
      }
      if (message.type === "show" || message.type === "ping") channel.post({ type: "here", project, task });
    });
    channel.post({ type: "here", project, task });
    const leave = () => channel.post({ type: "gone", project, task });
    window.addEventListener("pagehide", leave);
    const stops = [view.start(), $effect.root(() => {
      // A reload of the window shows the same.
      $effect(() => {
        if (!view.page) return;
        this.#name ??= view.page.name; // an address without a name: when this process ends, another one must not take its place
        history.replaceState(null, "", windowAddress(view.page));
      });
    })];
    return () => {
      window.removeEventListener("pagehide", leave);
      for (const stop of stops) stop();
      channel.close();
    };
  }
}
