<script lang="ts">
  import { stage } from "../../.storybook/stage.svelte.ts";
  import { fakePanel, fixture as state, json, type FixtureName } from "../fixtures/index.ts";
  import type { Mode } from "../lib/types.ts";
  import type { Ui } from "../lib/ui.svelte.ts";
  import Frame from "./Frame.svelte";

  /** The frame of a story: a panel for the mode of the toolbar and a backend that behaves as the story asks. */
  interface Props {
    fixture: FixtureName;
    /** When the backend answers: always, only the first time, never (it waits), not at all, or with an error. */
    answers?: "always" | "once" | "never" | "nothing" | "error";
    prepare?: (ui: Ui) => void;
    terminal?: string;
  }
  let { fixture, answers = "always", prepare, terminal }: Props = $props();

  function make(mode: Mode) {
    let asked = 0;
    const panel = fakePanel({
      "GET /api/state": () => {
        asked++;
        if (answers === "never") return new Promise<object>(() => undefined);
        if (answers === "error") return json({ error: "aiflow.json: unexpected end of file" }, 500);
        if (answers === "nothing" || (answers === "once" && asked > 1)) throw new TypeError("no connection");
        return state(fixture, mode);
      },
    }, { mode, ...(terminal && { terminal }) });
    // The choices of an earlier story are in localStorage.
    Object.assign(panel.ui, { tab: "tasks", rail: false, project: "", group: "" });
    prepare?.(panel.ui);
    if (answers === "once") panel.store.subscribe(() => void setTimeout(panel.store.load)); // not after the 5 s of the poll
    return panel;
  }
</script>

{#key stage.mode}
  <Frame panel={make(stage.mode)} />
{/key}
