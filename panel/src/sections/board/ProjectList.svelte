<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { projectName } from "../../lib/tasks.ts";
  import { sortProjects } from "../../lib/ui.svelte.ts";

  /** The rows of the left column. Here only the names: the counts, groups and buttons come with the board task. */
  const { store, ui } = getPanel();
  const projects = $derived(sortProjects(store.state?.projects ?? [], ui.projectSort));
</script>

{#snippet row(name: string, selected: boolean, pick: () => void, note = "")}
  <button type="button" aria-pressed={selected} onclick={pick}><b title={name}>{name}</b><small>{note}</small></button>
{/snippet}

{@render row(T("Все проекты", "All projects"), !ui.project && !ui.group, () => ui.select(null), projects.length ? "" : T("проектов нет", "no projects"))}
{#each projects as project (project.key)}
  {@render row(projectName(project), ui.project === project.key, () => ui.select({ project: project.key }))}
{/each}

<style>
  button {
    display: flex; flex-direction: column; align-items: stretch; gap: 2px; width: 100%; padding: 8px 10px 9px 12px; border: 0; border-radius: 8px;
    background: transparent; color: var(--ink); font: inherit; line-height: normal; text-align: left; cursor: pointer;
  }
  button:hover { background: var(--surface-2); }
  button[aria-pressed="true"] { background: var(--step); }
  b { font-size: 13.5px; font-weight: 600; line-height: 24px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  small { min-height: 22px; font-size: 12px; color: var(--ahead); }
</style>
