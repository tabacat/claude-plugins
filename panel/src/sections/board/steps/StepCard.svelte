<script lang="ts">
  import type { Snippet } from "svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { projectName } from "../../../lib/tasks.ts";
  import type { LiveTask } from "../model/live.ts";
  import { boardOf } from "../state.svelte.ts";

  /** The frame of a card in "Current steps": clicking the card or id opens the session chat (or falls back to the board row); the corner button shows the row on the board. */
  interface Props {
    live: LiveTask;
    showProject: boolean;
    /** Tooltip and label for the secondary "Show on board" button (and fallback when `onopen` is absent). */
    tip: string;
    name: string;
    when: string;
    /** Opens the session of the step. */
    onopen?: () => void;
    openTip?: string;
    /** The right side of the first line. */
    aside: Snippet;
    children?: Snippet;
    foot?: Snippet;
  }
  let { live, showProject, tip, name, when, onopen, openTip, aside, children, foot }: Props = $props();
  const board = boardOf(getPanel());

  const primary = () => (onopen ? onopen() : board.goTo(live.project.key, live.task.id));
  const primaryTip = $derived(onopen ? (openTip ?? tip) : tip);

  function pressed(event: MouseEvent): void {
    if (!(event.target as Element).closest("button, a, [aria-disabled]")) primary();
  }
</script>

<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
<div class={["card", live.kind]} data-step={live.ref} onclick={pressed}>
  <div class="line">
    <i></i>
    <button type="button" class="id" title={primaryTip} onclick={primary}>{live.task.id}</button>
    {#if showProject}<span class="project"><span class="dot">{"· "}</span>{projectName(live.project)}</span>{/if}
    <span class="aside">
      {@render aside()}
      <button type="button" class="goto" title={tip} aria-label={tip} onclick={() => board.goTo(live.project.key, live.task.id)}>
        <Icon name="board" size={13} />
      </button>
    </span>
  </div>
  {#if live.task.title}<div class="title" title={live.task.title}>{live.task.title}</div>{/if}
  {#if name}
    <div class="step">
      <span class="name">{name}</span>
      {#if when}<span class="when">{when}</span>{/if}
    </div>
  {/if}
  {@render children?.()}
  <div class="foot">{@render foot?.()}</div>
</div>

<style>
  .card {
    display: flex; flex-direction: column; gap: 3px; padding: 8px 10px 9px; border-radius: 8px;
    background: var(--surface); box-shadow: inset 0 0 0 1px var(--line); font-size: 13px; line-height: normal;
    cursor: pointer; transition: box-shadow .12s, background .12s;
  }
  .card :global([aria-disabled]) { cursor: default; }
  .wait { background: var(--wait-soft); box-shadow: none; --name: var(--w-wait); --dot: var(--wait-ring); }
  .fail { background: var(--fail-soft); box-shadow: none; --name: var(--w-fail); --dot: var(--fail-ring); }
  .goal { background: var(--goal-soft); box-shadow: none; --name: var(--goal-text); --dot: var(--goal-strong); }
  .run { --name: var(--w-run); --dot: var(--run); }
  .card:hover { box-shadow: inset 0 0 0 1.5px var(--track); }
  .line { display: flex; align-items: center; gap: 8px; min-width: 0; }
  i { width: 10px; height: 10px; border-radius: 50%; flex: none; background: var(--dot, var(--w-idle)); }
  .run i { box-shadow: 0 0 0 4px color-mix(in srgb, var(--run) 18%, transparent); }
  .blocked i { background: var(--surface); box-shadow: inset 0 0 0 2px var(--w-idle); }
  button { padding: 0; border: 0; border-radius: 4px; background: transparent; font: inherit; line-height: 1; cursor: pointer; text-align: left; }
  button:hover { text-decoration: underline; text-underline-offset: 3px; }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  .id { font-size: 13px; font-weight: 600; color: var(--ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .card:hover .id { text-decoration: underline; text-underline-offset: 3px; }
  .project { font-size: 12px; color: var(--muted); min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .aside { margin-left: auto; flex: none; display: inline-flex; align-items: center; gap: 6px; font-size: 11.5px; color: var(--faint); font-variant-numeric: tabular-nums; white-space: nowrap; }
  .aside > :global(.ci) { margin-top: 2px; }
  .goto {
    display: inline-flex; align-items: center; justify-content: center; width: 22px; height: 22px; border-radius: 5px;
    color: var(--muted); opacity: .5; transition: opacity .12s, background .12s, color .12s;
  }
  .card:hover .goto, .goto:focus-visible { opacity: 1; }
  .goto:hover { background: var(--soft-hover); color: var(--ink); text-decoration: none; }
  .title {
    padding-left: 18px; font-size: 12.5px; line-height: 1.35; color: var(--ink-2); overflow-wrap: anywhere; overflow: hidden;
    display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2;
  }
  .step { display: flex; align-items: baseline; gap: 8px; padding-left: 18px; }
  .name { font-size: 12.5px; line-height: normal; font-weight: 600; color: var(--name, var(--ink-2)); }
  .when { font-size: 11.5px; color: var(--faint); }
  .foot { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; padding-left: 18px; margin-top: 2px; }
  .foot:not(:has(> :global(*))) { display: none; }
  :global([data-phone]) button { min-width: var(--tap); min-height: var(--tap); }
  :global([data-phone]) .goto { opacity: 1; width: var(--tap); height: var(--tap); }
  :global([data-phone]) .id { font-size: 14px; line-height: 1.25; white-space: normal; overflow-wrap: anywhere; }
  /* The name of the project goes under the id when both do not fit into the line. */
  :global([data-phone]) .line { flex-wrap: wrap; row-gap: 0; }
  :global([data-phone]) .id { flex: 0 1 auto; max-width: calc(100% - 90px); }
  :global([data-phone]) .project { order: 1; flex: 1 0 100%; padding-left: 18px; white-space: normal; overflow-wrap: anywhere; }
  :global([data-phone]) .dot { display: none; }
  :global([data-phone]) .aside { flex: none; }
  :global([data-phone]) .title { display: block; }
</style>
