<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import BoardStage from "./BoardStage.svelte";
  import Bricks from "./Bricks.svelte";
  import { brickProject } from "./examples.ts";

  const { Story } = defineMeta({ title: "Board/Step bricks" });
</script>

<Story name="Kinds" asChild>
  <BoardStage data={brickProject}>{#snippet children(projects)}<Bricks project={projects[0]!} />{/snippet}</BoardStage>
</Story>
