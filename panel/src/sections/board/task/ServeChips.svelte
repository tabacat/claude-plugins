<script lang="ts">
  import Chip from "../../../kit/Chip.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import type { Task } from "../../../lib/types.ts";

  /** The live processes of a task that one can open. */
  let { task }: { task: Task } = $props();
</script>

{#each task.serve ?? [] as one (one.name)}
  {#if one.alive && one.url}<Chip kind="serve" href={one.url} title={T("Процесс задачи (aiflow serve)", "Task process (aiflow serve)")}>{one.name} :{one.port}</Chip>{/if}
{/each}
