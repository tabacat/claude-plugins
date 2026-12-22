<script lang="ts">
  import { fullTime, time } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import type { Task } from "../../../lib/types.ts";

  /** When the task was made, when it changed its step, and when a session last worked on it. */
  let { task }: { task: Task } = $props();
  const updated = $derived(task.updated_at || task.created_at);
</script>

{#if updated}
  <span class="dates" title={(task.created_at ? T(`Создана ${fullTime(task.created_at)}; обновлена `, `Created ${fullTime(task.created_at)}; updated `) : T("Обновлена ", "Updated ")) + fullTime(updated)}>
    {task.created_at ? T(`создана ${time(task.created_at)} · `, `created ${time(task.created_at)} · `) : ""}{T("обновлена", "updated")}
    {time(updated)}
    {#if task.active_at}
      · <span title={T("Сессия или ревью последний раз работали ", "The session or the review last worked ") + fullTime(task.active_at)}>{T("работа в", "active at")} {time(task.active_at)}</span>
    {/if}
  </span>
{/if}

<style>
  .dates { font-size: 11.5px; color: var(--faint); white-space: nowrap; }
</style>
