<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import GoalRow from "../goal/GoalRow.svelte";
  import { isGoal } from "../model/goals.ts";
  import BoardStage from "./BoardStage.svelte";
  import { goalWith } from "./examples.ts";
  import { makeProject } from "../testing.ts";
  import { inRow, press } from "./press.ts";

  const { Story } = defineMeta({ title: "Board/Goal" });
</script>

{#snippet goals(projects: import("../../../lib/types.ts").Project[])}
  {#each projects as project (project.key)}
    {#each project.tasks?.filter(isGoal) as goal (goal.id)}<GoalRow {project} {goal} />{/each}
  {/each}
{/snippet}

<Story name="A round runs" asChild><BoardStage data="goal" children={goals} /></Story>
<Story name="The session decides" asChild><BoardStage data="goaldeciding" children={goals} /></Story>
<Story name="Needs the user" asChild><BoardStage data="goalhuman" children={goals} /></Story>
<Story name="Out of rounds" asChild><BoardStage data="goalout" children={goals} /></Story>
<Story name="Reached" asChild><BoardStage data="goalreached" children={goals} /></Story>
<Story name="First round without tasks" asChild>
  <BoardStage data={() => [makeProject({ tasks: [goalWith({})] })]} children={goals} />
</Story>
<Story name="Round log" asChild>
  <BoardStage data="goal" children={goals} prepare={() => press(inRow("funnel-dashboard", "button.rounds"))} />
</Story>
