<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import ProjectSection from "../project/ProjectSection.svelte";
  import BoardStage from "./BoardStage.svelte";

  const { Story } = defineMeta({ title: "Board/Page", component: BoardStage, parameters: { layout: "fullscreen" } });
</script>

{#snippet narrow(projects: import("../../../lib/types.ts").Project[])}
  <div class="narrow-board">
    {#each projects as project (project.key)}<ProjectSection {project} />{/each}
  </div>
{/snippet}

<Story name="Several projects" args={{ data: "board" }} />
<Story name="Narrow panel (384px)" asChild><BoardStage data="board" children={narrow} /></Story>
<Story name="Every kind of row" args={{ data: "rows" }} />
<Story name="One project" args={{ data: "board", prepare: (_, key, { ui }) => ui.select({ project: key("shop-api") }) }} />
<Story name="A group (local)" args={{ data: "board", prepare: (_, _key, { ui, store }) => ui.select({ group: store.state?.project_groups?.[0]?.id ?? "" }) }} />
<Story name="A goal" args={{ data: "goal" }} />
<Story name="A goal (narrow 384px)" asChild><BoardStage data="goal" children={narrow} /></Story>
<Story name="Finished tasks open" args={{ data: "rows", prepare: (board, key) => board.toggleFinished(key("shop-api")) }} />
<Story name="Connected tasks stand out" args={{ data: "rows", prepare: (board, key) => board.toggleHighlight(`${key("shop-api")}|login-rate-limit`, `${key("shop-api")}|login-rate-limit`) }} />
<Story name="No projects" args={{ data: "noprojects" }} />

<style>
  .narrow-board { width: 384px; container: board / inline-size; padding: 10px 10px 20px; }
</style>
