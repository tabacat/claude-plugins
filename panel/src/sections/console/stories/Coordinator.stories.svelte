<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import CoordinatorStage from "./CoordinatorStage.svelte";

  const { Story } = defineMeta({ title: "Console/Coordinator session", component: CoordinatorStage, parameters: { layout: "fullscreen" } });
</script>

<Story name="Stale context" args={{ stale: true }} />
<Story name="Stale context, narrow" args={{ stale: true, width: 380 }} />
<Story name="Stale context, size not known" args={{ stale: true, tokens: null }} />
<Story name="New session starts" args={{ stale: true, busy: true }} />
<Story name="New session, nothing said yet" args={{ fresh: "empty" }} />
<Story name="New session, narrow" args={{ fresh: "talk", width: 380 }} />
<Story name="New session with a talk" args={{ fresh: "talk", earlier: true }} />
