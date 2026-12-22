<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project } from "../../../lib/types.ts";
  import { openSession } from "../../console/index.ts";
  import type { GoalTask } from "../model/goals.ts";
  import { boardOf } from "../state.svelte.ts";

  /** What the user can do when a goal waits for an answer or has no rounds left. */
  let { project, goal }: { project: Project; goal: GoalTask } = $props();
  const panel = getPanel();
  const board = boardOf(panel);
  const MORE = 5;
  const busy = $derived(panel.actions.isBusy(project.key, goal.id));
  const target = $derived({ project: project.key, task: goal.id });
</script>

{#if goal.goal_info.state === "human"}
  {#if board.access.sessions && goal.session?.id}
    <Button size="s" variant="primary" title={T("Ответ даётся в консоли сессии цели", "The answer is given in the goal session's console")} onclick={() => openSession(panel, project.key, goal.id)}>{T("Ответить", "Answer")}</Button>
  {/if}
  <Button size="s" disabled={busy} onclick={() => (board.dialog = { kind: "rounds", ...target })}>{T("Ещё круги…", "More rounds…")}</Button>
{:else if goal.goal_info.state === "out"}
  <Button size="s" variant="primary" disabled={busy} onclick={() => board.addRounds(project.key, goal.id, MORE)}>{T(`Ещё ${MORE} кругов`, `${MORE} more rounds`)}</Button>
  <Button size="s" variant="ghost" disabled={busy} onclick={() => (board.dialog = { kind: "cancel", ...target })}>{T("Снять цель", "Cancel the goal")}</Button>
{/if}
