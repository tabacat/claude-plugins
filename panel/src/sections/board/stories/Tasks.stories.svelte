<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import CurrentSteps from "../CurrentSteps.svelte";
  import TaskRow from "../task/TaskRow.svelte";
  import BoardStage from "./BoardStage.svelte";
  import { brickProject, lostProject } from "./examples.ts";
  import { inRow, press } from "./press.ts";

  const { Story } = defineMeta({ title: "Board/Task" });
</script>

{#snippet rows(projects: import("../../../lib/types.ts").Project[])}
  {#each projects[0]!.tasks as task (task.id)}<TaskRow project={projects[0]!} {task} />{/each}
{/snippet}

<Story name="Rows" asChild><BoardStage data={brickProject} children={rows} /></Story>
<Story name="Rows (narrow 384px)" asChild>
  <BoardStage data={brickProject}>{#snippet children(projects)}<div class="narrow-board">{@render rows(projects)}</div>{/snippet}</BoardStage>
</Story>
<Story name="Lost connection" asChild><BoardStage data={lostProject} children={rows} /></Story>
<Story name="All steps" asChild>
  <BoardStage data={brickProject} children={rows} prepare={() => press(inRow("reviewing", "button.steps"))} />
</Story>
<Story name="Menu" asChild>
  <BoardStage data={brickProject} children={rows} prepare={() => press(inRow("working", "button[aria-haspopup=menu]"))} />
</Story>
<Story name="Menu: automatic approval" asChild>
  <BoardStage data={brickProject} children={rows} prepare={() => press(inRow("auto", "button[aria-haspopup=menu]"))} />
</Story>
<Story name="Current steps" asChild>
  <BoardStage data="board">{#snippet children()}<div class="column"><CurrentSteps /></div>{/snippet}</BoardStage>
</Story>

<style>
  .column { width: 340px; }
  .narrow-board { width: 384px; container: board / inline-size; }
</style>
