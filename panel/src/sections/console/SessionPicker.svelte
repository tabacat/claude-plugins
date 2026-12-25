<script lang="ts">
  import { beside } from "../../kit/beside.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import type { SessionStep } from "../../lib/types.ts";
  import Dot from "./Dot.svelte";
  import Glyph from "./Glyph.svelte";
  import { itemTone } from "./info.ts";
  import { itemLabel, itemRole, sessionGroups, sessionItems } from "./session.ts";
  import type { Tab } from "./tab.svelte.ts";

  /** The session of the tab, and the list of all sessions of its task. With one session there is nothing to choose: only the role. */
  let { tab, role, onpick }: { tab: Tab; role: string; onpick: (key: string) => void } = $props();
  let open = $state(false);
  let box = $state<HTMLElement>();
  let button = $state<HTMLElement>();
  const task = $derived(tab.taskData);
  const count = $derived(sessionItems(task).length);
  const shownRole = $derived(tab.item ? itemRole(task, tab.item) : role);

  const words: Record<string, () => string> = {
    working: () => T("идёт", "running"), waiting: () => T("ждёт вас", "waits for you"), failed: () => T("упала", "failed"),
  };
  const stateOf = (item: SessionStep): string => (item === tab.item ? T("открыта", "open") : (words[item.state]?.() ?? ""));

  function outside(event: Event) {
    if (open && !box?.contains(event.target as Node)) open = false;
  }
  function keydown(event: KeyboardEvent) {
    if (!open || event.key !== "Escape") return;
    event.preventDefault();
    event.stopPropagation();
    open = false;
    button?.focus();
  }
  function choose(key: string) {
    open = false;
    onpick(key);
  }
</script>

<svelte:document onpointerdowncapture={outside} onkeydowncapture={keydown} />

{#if count < 2}
  {#if role}<span class="only">{role}</span>{/if}
{:else}
  <span class="picker" bind:this={box}>
    <button type="button" class="open" aria-haspopup="listbox" aria-expanded={open} bind:this={button} onclick={() => (open = !open)}
      title={T("Все сессии задачи по шагам", "All the task's sessions by step")}>
      <span class="label">{tab.item ? itemLabel(task, tab.item) : T("Сессии", "Sessions")}</span>
      {#if shownRole}<span class="role">· {shownRole}</span>{/if}
      <span class="count">{T(`сессий: ${count}`, `sessions: ${count}`)}</span><Glyph name="down" />
    </button>
    {#if open}
      <div class="list" role="listbox" aria-label={T("Сессии задачи", "The task's sessions")} {@attach beside(() => button!, () => (open = false), { height: 432 })}>
        {#each sessionGroups(task) as group, i (i)}
          <div class="group" role="presentation">{group.name}</div>
          {#each group.rows as { item, label, role } (item.key)}
            <button type="button" class={["row", { on: item === tab.item }]} role="option" aria-selected={item === tab.item} onclick={() => choose(item.key)}>
              <Dot tone={itemTone(item)} large /><span class="text">{label} <span class="faint">· {role}</span></span>
              {#if stateOf(item)}<span class="state">{stateOf(item)}</span>{/if}
            </button>
          {/each}
        {/each}
      </div>
    {/if}
  </span>
{/if}

<style>
  .only { font-size: 12.5px; color: var(--ink-2); }
  .picker { display: contents; }
  button { font: inherit; font-size: 12.5px; line-height: normal; color: var(--ink); background: transparent; cursor: pointer; }
  .open { display: inline-flex; align-items: center; gap: 6px; min-height: 28px; min-width: 0; padding: 0 8px; border: 1px solid transparent; border-radius: 6px; }
  .open:hover { background: var(--surface-2); }
  .open[aria-expanded="true"] { background: var(--soft-hover); border-color: var(--line-strong); }
  .label { font-weight: 600; }
  .role { color: var(--muted); }
  .count { font-size: 11.5px; color: var(--faint); }
  .list {
    position: fixed; z-index: 90; width: 352px; max-width: calc(100vw - 16px);
    overflow-y: auto; padding: 6px; border-radius: 10px; background: var(--surface); box-shadow: var(--sh-pop);
  }
  .group { padding: 8px 8px 3px; font-size: 11.5px; font-weight: 600; color: var(--faint); }
  .row { display: flex; align-items: center; gap: 8px; width: 100%; padding: 6px 8px; border: 0; border-radius: 6px; text-align: left; }
  .row:hover { background: var(--surface-2); }
  .on, .on:hover { background: var(--live-bg); box-shadow: inset 0 0 0 1px var(--run); }
  .row :global(.dot:not(.run, .wait, .fail)) { background: var(--st-off); }
  .text { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; }
  .faint { color: var(--faint); }
  .state { font-size: 11.5px; color: var(--faint); white-space: nowrap; }
</style>
