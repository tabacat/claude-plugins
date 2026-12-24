<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import GoalRow from "../goal/GoalRow.svelte";
  import { isGoal } from "../model/goals.ts";
  import BoardStage from "./BoardStage.svelte";
  import { goalWith } from "./examples.ts";
  import { makeProject, makeTask } from "../testing.ts";
  import { inRow, press } from "./press.ts";

  const { Story } = defineMeta({ title: "Board/Goal" });

  const inRound = { goal: "speed-up", goal_round: 1 };
  /** A round with two finished tasks and one that runs. */
  const withFinished = () => [makeProject({
    tasks: [
      goalWith({ tasks: 3, finished: 2 }),
      makeTask("cache-pages", { ...inRound, title: "Cache the pages of the catalogue" }),
      makeTask("small-images", { ...inRound, title: "Smaller images", state: "merged", stage: 7 }),
      makeTask("old-banner", { ...inRound, title: "Remove the old banner", state: "cancelled" }),
    ],
  })];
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
<Story name="Finished tasks, folded" asChild><BoardStage data={withFinished} children={goals} /></Story>
<Story name="Finished tasks, open" asChild><BoardStage data={withFinished} children={goals} prepare={() => press(inRow("speed-up", ".fold"))} /></Story>
<Story name="Only finished tasks" asChild><BoardStage data={() => withFinished().map((project) => ({ ...project, tasks: project.tasks?.filter((task) => task.state !== "in_progress") }))} children={goals} /></Story>
<Story name="Round log" asChild>
  <BoardStage data="goal" children={goals} prepare={() => press(inRow("funnel-dashboard", "button.rounds"))} />
</Story>
