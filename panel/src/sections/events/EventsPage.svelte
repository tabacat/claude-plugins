<script lang="ts">
  import { clock } from "../../lib/format.ts";
  import { pl, plRu, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { byDay, latestEvents } from "./events.ts";

  const { store } = getPanel();
  const projects = $derived(store.state?.projects ?? []);
  const events = $derived(latestEvents(projects));
  const days = $derived(byDay(events));
  /** The kinds that need the user now or soon. */
  const tone = (kind: string) =>
    ["needs_human", "error", "after_merge_failed"].includes(kind) ? "fail" : ["plan_ready", "needs_input"].includes(kind) ? "wait" : undefined;
</script>

<div class="page">
  <div class="head">
    <h1>{T("События", "Events")}</h1>
    {#if events.length}
      <span>{T(`последние ${events.length} ${plRu(events.length, "событие", "события", "событий")}`, `last ${events.length} ${pl(events.length, "event", "events")}`)}</span>
    {/if}
  </div>
  {#each days as day (day.key)}
    <section aria-label={day.title}>
      <h2>{day.title}</h2>
      <ol>
        {#each day.events as event (event.key)}
          <li>
            <time datetime={event.at}>{clock(event.at)}</time>
            <span class="text">{#if projects.length > 1}<b>{event.project}</b>{/if}<span class={tone(event.kind)}>{event.text}</span></span>
          </li>
        {/each}
      </ol>
    </section>
  {:else}
    {#if store.state}<div class="empty">{T("Событий пока нет.", "No events yet.")}</div>{/if}
  {/each}
</div>

<style>
  .page { display: flex; flex-direction: column; gap: 14px; max-width: 1400px; margin: 0 auto; line-height: normal; }
  .head { display: flex; align-items: center; flex-wrap: wrap; gap: 16px; }
  .head span { margin-left: auto; font-size: 12.5px; color: var(--muted); }
  h1 { font-size: 20px; font-weight: 650; margin: 0; }
  section { display: flex; flex-direction: column; gap: 8px; }
  h2 { font-size: 13px; font-weight: 650; color: var(--ink-2); margin: 0; }
  ol { list-style: none; margin: 0; padding: 4px 0; background: var(--surface); border-radius: 12px; }
  li { display: grid; grid-template-columns: 52px minmax(0, 1fr); gap: 10px; padding: 7px 16px; font-size: 13.5px; }
  li + li { border-top: 1px solid var(--surface-2); }
  time { font-size: 12.5px; color: var(--faint); font-variant-numeric: tabular-nums; padding-top: 1px; }
  .text { min-width: 0; line-height: 1.45; }
  b { font-size: 12px; font-weight: 600; color: var(--muted); margin-right: 8px; }
  .fail { color: var(--fail); }
  .wait { color: var(--wait); }
  .empty { background: var(--surface); border-radius: 12px; padding: 28px; text-align: center; font-size: 13.5px; color: var(--muted); }
</style>
