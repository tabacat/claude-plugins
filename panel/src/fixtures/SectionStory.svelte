<script lang="ts">
  import type { Component } from "svelte";
  import { stage } from "../../.storybook/stage.svelte.ts";
  import type { Panel } from "../lib/panel.svelte.ts";
  import type { Mode, PanelState } from "../lib/types.ts";
  import type { TabName } from "../lib/ui.svelte.ts";
  import { fakePanel, fixture as state, type FixtureName, type Routes } from "./index.ts";
  import SectionStage from "./SectionStage.svelte";

  /** A section in a story: a panel for the mode of the toolbar with the state of a fixture. */
  interface Props {
    Section: Component;
    also?: Component;
    tab?: TabName;
    fixture?: FixtureName;
    /** Only for this mode, whatever the toolbar says. */
    mode?: Mode;
    routes?: (mode: Mode) => Routes;
    change?: (state: PanelState) => void;
    prepare?: (panel: Panel) => void;
  }
  let { Section, also, tab = "tasks", fixture = "board", mode, routes, change, prepare }: Props = $props();
  const shown = $derived(mode ?? stage.mode);

  function make(mode: Mode): Panel {
    const panel = fakePanel({
      "GET /api/state": () => {
        const answer = state(fixture, mode);
        change?.(answer);
        return answer;
      },
      ...routes?.(mode),
    }, { mode });
    // The choices of an earlier story are in localStorage.
    Object.assign(panel.ui, { tab, project: "", group: "" });
    prepare?.(panel);
    return panel;
  }
</script>

{#key shown}
  <SectionStage panel={make(shown)} {Section} {also} />
{/key}
