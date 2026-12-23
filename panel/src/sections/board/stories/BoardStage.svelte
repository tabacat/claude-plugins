<script lang="ts">
  import type { Snippet } from "svelte";
  import { stage } from "../../../../.storybook/stage.svelte.ts";
  import { fakePanel, fixture as captured, type FixtureName, type Routes } from "../../../fixtures/index.ts";
  import { StoryService } from "../../../fixtures/service.ts";
  import Frame from "../../../frame/Frame.svelte";
  import { lang } from "../../../lib/lang.svelte.ts";
  import type { Panel } from "../../../lib/panel.svelte.ts";
  import type { Mode, Project } from "../../../lib/types.ts";
  import { type BoardState, boardOf } from "../state.svelte.ts";
  import { makeState } from "../testing.ts";
  import Part from "./Part.svelte";

  /** What a story of the board stands on: a panel for the mode of the toolbar. With `children` only this part is drawn, else the whole page. */
  interface Props {
    /** A captured state, or projects made for the story. */
    data: FixtureName | (() => Project[]);
    /** What the backend answers in its own way: by default every page and console works. */
    routes?: Routes;
    /** After the first state: what is open. `key` gives the key of a project by its name (on the server it has the node in it). */
    prepare?: (board: BoardState, key: (name: string) => string, panel: Panel) => unknown;
    children?: Snippet<[Project[]]>;
  }
  let { data, routes = {}, prepare, children }: Props = $props();

  function make(mode: Mode): Panel {
    const service = new StoryService(() => (typeof data === "string" ? captured(data, mode) : { ...makeState(data()), lang: lang() }));
    const panel = fakePanel({ ...service.routes, ...routes }, { mode, connections: service.connections });
    // The choices of an earlier story are in localStorage.
    Object.assign(panel.ui, { tab: "tasks", rail: false, project: "", group: "" });
    return panel;
  }

  const started = (panel: Panel) => () => {
    void panel.store.load().then(() => {
      const key = (name: string) => panel.store.state?.projects.find((project) => project.name === name)?.key ?? "";
      // The page draws the state first: a story can press what is on it.
      setTimeout(() => prepare?.(boardOf(panel), key, panel), 50);
    });
  };
</script>

{#key stage.mode}
  {const panel = make(stage.mode)}
  <div {@attach started(panel)}>
    {#if children}<Part {panel}>{#snippet part(projects)}{@render children(projects)}{/snippet}</Part>{:else}<Frame {panel} />{/if}
  </div>
{/key}
