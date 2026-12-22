<script lang="ts">
  import Skeleton from "../../kit/Skeleton.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import NotPorted from "../NotPorted.svelte";
  import { stepCounts } from "./index.ts";

  /** "Current steps" of the right column. Here only its empty states: the cards come with the board task. */
  const panel = getPanel();
  const { store } = panel;
</script>

{#if !store.state}
  <div><Skeleton kind="cards" rows={4} /></div>
{:else if !stepCounts(panel).total}
  <p>{store.state.projects.length ? T("Задач в работе нет.", "No tasks in progress.") : T("Проектов нет — задач тоже.", "No projects — no tasks either.")}</p>
{:else}
  <NotPorted name={T("Текущие шаги", "Current steps")} />
{/if}

<style>
  div { padding: 10px 14px 24px; }
  p { margin: 0; padding: 28px 14px; color: var(--muted); }
</style>
