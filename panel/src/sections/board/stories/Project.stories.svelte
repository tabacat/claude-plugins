<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import ProjectList from "../ProjectList.svelte";
  import ProjectSection from "../project/ProjectSection.svelte";
  import BoardStage from "./BoardStage.svelte";
  import { headerProjects } from "./examples.ts";

  const { Story } = defineMeta({ title: "Board/Project" });
</script>

<Story name="Headers" asChild>
  <BoardStage data={headerProjects}>
    {#snippet children(projects)}{#each projects as project (project.key)}<ProjectSection {project} />{/each}{/snippet}
  </BoardStage>
</Story>
<Story name="List with groups (local)" asChild>
  <BoardStage data="board">{#snippet children()}<div class="column"><ProjectList /></div>{/snippet}</BoardStage>
</Story>

<style>
  .column { width: 300px; }
</style>
