<script lang="ts">
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { sortProjects } from "../../lib/ui.svelte.ts";
  import { nodeGroups } from "./model/groups.ts";
  import { projectsIn } from "./model/live.ts";
  import NodeSection from "./project/NodeSection.svelte";
  import ProjectSection from "./project/ProjectSection.svelte";

  /** The projects that the selection on the left leaves, with their tasks. */
  const { store, ui, server } = getPanel();
  const shown = $derived(projectsIn(store.state, ui));
  const sorted = $derived(sortProjects(shown, ui.projectSort));
</script>

{#if server}
  {#each nodeGroups(shown, sorted) as { node, projects } (node.id)}<NodeSection {node} {projects} />{/each}
{:else}
  {#each sorted as project (project.key)}<ProjectSection {project} />{/each}
{/if}
