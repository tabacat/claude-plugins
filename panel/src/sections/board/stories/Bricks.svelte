<script lang="ts">
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project } from "../../../lib/types.ts";
  import { depsOf } from "../model/live.ts";
  import { lookOf } from "../model/look.ts";
  import StepBrick from "../task/StepBrick.svelte";

  /** The bricks of all tasks of a project, each under the name of its task. */
  let { project }: { project: Project } = $props();
  const { store } = getPanel();
</script>

{#each project.tasks as task (task.id)}
  <div>
    <h3>{task.title}</h3>
    <StepBrick {project} {task} look={lookOf(depsOf(store.state), project, task)} />
  </div>
{/each}

<style>
  h3 { margin: 0 0 5px; font-size: 12px; font-weight: 500; color: var(--ink-3); }
</style>
