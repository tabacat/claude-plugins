<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import GoalButtons from "../goal/GoalButtons.svelte";
  import { goalNeedsYou, goalStep, type GoalTask } from "../model/goals.ts";
  import type { LiveTask } from "../model/live.ts";
  import StepCard from "./StepCard.svelte";
  import StepNote from "./StepNote.svelte";

  let { live, goal, showProject }: { live: LiveTask; goal: GoalTask; showProject: boolean } = $props();
  const card = $derived(goalStep(live.project, goal));
  const info = $derived(goal.goal_info);
</script>

<StepCard {live} {showProject} name={card.name} when={card.when} tip={T("Показать цель на доске", "Show the goal on the board")}>
  {#snippet aside()}
    <span title={T(`Задач цели сделано: ${info.finished} из ${info.tasks}`, `Goal tasks done: ${info.finished} of ${info.tasks}`)}>{T("сделано", "done")} {info.finished}/{info.tasks}</span>
  {/snippet}
  <StepNote text={card.note} />
  {#snippet foot()}{#if goalNeedsYou(goal)}<GoalButtons project={live.project} {goal} />{/if}{/snippet}
</StepCard>
