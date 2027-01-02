<script lang="ts">
  import { fullTime, time } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { refOf } from "../model/deps.ts";
  import { depsOf } from "../model/live.ts";
  import { lookOf } from "../model/look.ts";
  import { boardOf } from "../state.svelte.ts";
  import AllSteps from "../task/AllSteps.svelte";
  import PrChip from "../task/PrChip.svelte";

  /** A task of a past round in one line. Without `task` the board no longer has it. */
  let { project, id, task }: { project: Project; id: string; task: Task | null } = $props();
  const panel = getPanel();
  const board = boardOf(panel);
  const ref = $derived(refOf(project.key, id));
  const at = $derived(task?.state_at || task?.updated_at);
</script>

<div class={["past", board.emphasis(ref), { raised: board.isPopupOpen("steps", ref) }]} data-row={ref}>
  <span class="mark" aria-hidden="true">✓</span><span class="id">{id}</span>
  {#if task}
    <span class="title">{task.title}</span>
    <span class="end">
      {#if at}<span class="when" title={fullTime(at)}>{T("смержена", "merged")} {time(at)}</span>{/if}
      <PrChip {task} />
      <span class="steps"><AllSteps {project} {task} look={lookOf(depsOf(panel.store.state), project, task)} small /></span>
    </span>
  {/if}
</div>

<style>
  .past { position: relative; display: flex; align-items: center; gap: 10px; padding: 9px 14px; min-width: 0; font-size: 13px; --popup-left: 40px; --popup-right: 8px; }
  .past + :global(.past) { border-top: 1px solid var(--line); }
  .dim { opacity: .32; }
  .focus { background: var(--focus-bg); }
  .raised { z-index: 13; }
  .mark {
    flex: none; width: 16px; height: 16px; border-radius: 50%; display: flex; align-items: center; justify-content: center; font-size: 10px; font-weight: 700;
    background: var(--pr-draft); color: var(--pr-draft-ink);
  }
  .id { flex: none; font-size: 13.5px; font-weight: 650; color: var(--ink-2); white-space: nowrap; }
  .title { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--muted); }
  .end { margin-left: auto; flex: none; display: flex; align-items: center; gap: 8px; }
  .when { font-size: 11.5px; color: var(--faint); white-space: nowrap; }
  .end :global(.chip.pr) { min-height: 20px; padding: 2px 8px; font-size: 11.5px; }
  .steps { flex: none; min-width: 82px; height: 28px; display: flex; justify-content: flex-end; }
  @container board (max-width: 640px) {
    .past { flex-wrap: wrap; gap: 4px 8px; padding: 7px 9px; font-size: 12.5px; --popup-left: 0; --popup-right: 0; --popup-width: auto; }
    .id { flex: 1 1 0; min-width: 0; font-size: 13px; white-space: normal; overflow-wrap: anywhere; }
    .title { flex-basis: 100%; font-size: 12px; white-space: normal; overflow-wrap: anywhere; }
    .end { margin-left: 0; flex: 1 1 100%; flex-wrap: wrap; gap: 6px; }
    .steps { height: auto; margin-left: auto; min-width: 0; }
  }
  :global([data-phone]) .past { flex-wrap: wrap; gap: 6px 10px; padding: 10px 12px; --popup-left: 8px; }
  :global([data-phone]) .id { flex: 1 1 0; min-width: 0; white-space: normal; overflow-wrap: anywhere; }
  :global([data-phone]) .title { flex-basis: 100%; white-space: normal; overflow-wrap: anywhere; }
  :global([data-phone]) .end { margin-left: 0; flex: 1 1 100%; flex-wrap: wrap; }
  :global([data-phone]) .steps { height: auto; margin-left: auto; }
</style>
