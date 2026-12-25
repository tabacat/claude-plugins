<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import ApprovalThresholds from "./ApprovalThresholds.svelte";

  const { Story } = defineMeta({
    title: "Sections/Settings/Permission thresholds",
    component: ApprovalThresholds,
    args: { values: { claude: { five_hour: 80, week: 60 } }, save: () => undefined },
  });
</script>

<Story name="Set for Claude" />
<Story name="All off" args={{ values: {} }} />
<Story name="A value from the file" args={{ values: { claude: { five_hour: 72 }, opencode: { month: 90 }, codex: { week: 85 } } }} />
<Story name="Loading" args={{ values: undefined }} />
