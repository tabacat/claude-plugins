<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { openSession } from "../../console/index.ts";
  import type { WaitAction } from "../model/tasks.ts";
  import { boardOf } from "../state.svelte.ts";

  /** What the user can do with a task that waits: in the row and in the card of "Current steps". */
  let { project, task, show }: { project: Project; task: Task; show: WaitAction[] } = $props();
  const panel = getPanel();
  const { actions } = panel;
  const board = boardOf(panel);
  const target = $derived({ project: project.key, id: task.id });
  const busy = $derived(actions.isBusy(project.key, task.id));
</script>

{#each show as action (action)}
  {#if action === "approve"}
    <Button size="s" variant="primary" disabled={busy} onclick={() => actions.act({ action: "approve", ...target })}>{T("Одобрить план", "Approve plan")}</Button>
  {:else if action === "answer"}
    <Button size="s" variant="primary" title={T("Откроет чат планировщика: ответьте там или напишите «реши сам»", "Opens the planner chat: answer there or write “decide yourself”")} onclick={() => openSession(panel, project.key, task.id)}>
      {T("Ответить", "Answer")}
    </Button>
  {:else if action === "retry"}
    <Button size="s" variant="primary" disabled={busy} onclick={() => actions.act({ action: "retry", ...target })}>{T("Повторить", "Retry")}</Button>
  {:else if action === "paths"}
    <Button size="s" disabled={busy} onclick={() => (board.dialog = { kind: "paths", project: project.key, task: task.id })}>{T("Разрешить пути…", "Allow paths…")}</Button>
  {:else}
    <Button size="s" onclick={() => openSession(panel, project.key, task.id)}>{T("Открыть сессию", "Open session")}</Button>
  {/if}
{/each}
