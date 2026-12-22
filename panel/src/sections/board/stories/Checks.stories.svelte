<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import CheckChip from "../ci/CheckChip.svelte";
  import { prChip, scriptsChip } from "../model/ci.ts";
  import TaskRow from "../task/TaskRow.svelte";
  import BoardStage from "./BoardStage.svelte";
  import { checkProject } from "./examples.ts";
  import { inRow, press } from "./press.ts";

  const { Story } = defineMeta({ title: "Board/Checks" });
</script>

{#snippet rows(projects: import("../../../lib/types.ts").Project[])}
  {#each projects[0]!.tasks as task (task.id)}<TaskRow project={projects[0]!} {task} />{/each}
{/snippet}

<Story name="Chips" asChild>
  <BoardStage data={checkProject}>
    {#snippet children(projects)}
      {#each projects[0]!.tasks as task (task.id)}
        {const scripts = scriptsChip(task)}
        <div>
          <CheckChip view={scripts ?? prChip(task)} target={{ kind: scripts ? "scripts" : "pr", project: projects[0]!.key, task: task.id }} />
          {task.title}
        </div>
      {/each}
    {/snippet}
  </BoardStage>
</Story>
<Story name="Window: a check failed" asChild><BoardStage data={checkProject} children={rows} prepare={() => press(inRow("ci-fail", "button.ci"))} /></Story>
<Story name="Window: the checks run" asChild><BoardStage data={checkProject} children={rows} prepare={() => press(inRow("ci-run", "button.ci"))} /></Story>
<Story name="Window: a script failed (local)" asChild><BoardStage data={checkProject} children={rows} prepare={() => press(inRow("cd-fail", "button.ci"))} /></Story>
