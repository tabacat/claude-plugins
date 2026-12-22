<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import BoardStage from "./BoardStage.svelte";

  const { Story } = defineMeta({ title: "Board/Page", component: BoardStage, parameters: { layout: "fullscreen" } });
</script>

<Story name="Several projects" args={{ data: "board" }} />
<Story name="Every kind of row" args={{ data: "rows" }} />
<Story name="One project" args={{ data: "board", prepare: (_, key, { ui }) => ui.select({ project: key("shop-api") }) }} />
<Story name="A group (local)" args={{ data: "board", prepare: (_, _key, { ui, store }) => ui.select({ group: store.state?.project_groups?.[0]?.id ?? "" }) }} />
<Story name="A goal" args={{ data: "goal" }} />
<Story name="Finished tasks open" args={{ data: "rows", prepare: (board, key) => board.toggleFinished(key("shop-api")) }} />
<Story name="Connected tasks stand out" args={{ data: "rows", prepare: (board, key) => board.toggleHighlight(`${key("shop-api")}|login-rate-limit`, `${key("shop-api")}|login-rate-limit`) }} />
<Story name="No projects" args={{ data: "noprojects" }} />
