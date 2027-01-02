<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import NarrowBoardDraft from "./NarrowBoardDraft.svelte";

  const { Story } = defineMeta({
    title: "Board/Narrow Panel Draft",
    component: NarrowBoardDraft,
  });
</script>

<Story name="Narrow board (384px)" args={{ mode: "board", width: 384 }} />
<Story name="Current steps click to chat (384px)" args={{ mode: "steps", width: 384 }} />
<Story name="Empty state (384px)" args={{ mode: "empty", width: 384 }} />
<Story name="Loading state (384px)" args={{ mode: "loading", width: 384 }} />
<Story name="Error state (384px)" args={{ mode: "error", width: 384 }} />
<Story name="Wide board comparison (860px)" args={{ mode: "board", width: 860 }} />
