<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import Chip, { type ChipKind } from "./Chip.svelte";
  import CiChip from "./CiChip.svelte";
  import Count from "./Count.svelte";

  const { Story } = defineMeta({ title: "Kit/Chip", component: Chip });
  const PULLS: ChipKind[] = ["pr-open", "pr-draft", "pr-merged", "pr-closed"];
  const KINDS: ChipKind[] = ["plain", "pill", "goal", "holds", "serve", "queue-on", "queue-paused", "queue-none"];
  const DEPENDENCIES: ChipKind[] = ["dep-run", "dep-wait", "dep-fail", "dep-hold", "dep-done", "dep-none"];
</script>

<Story name="Kinds" asChild>
  <p class="story-row">{#each KINDS as kind (kind)}<Chip {kind}>{kind}</Chip>{/each}</p>
  <p class="story-row">{#each DEPENDENCIES as kind (kind)}<Chip {kind}>{kind}</Chip>{/each}</p>
</Story>

<Story name="Pull requests" asChild>
  <p class="story-row">{#each PULLS as kind, index (kind)}<Chip {kind} href="https://example.com/pull/{index + 1}">PR #{index + 1}</Chip>{/each}</p>
</Story>

<Story name="Buttons" asChild>
  <p class="story-row">
    <Chip kind="holds" onclick={() => undefined}>add-search</Chip>
    <Chip kind="holds" on onclick={() => undefined}>add-search</Chip>
  </p>
</Story>

<Story name="CI" asChild>
  <p class="story-row">
    <CiChip state="ok" label="CI" counts={{ ok: 6 }} onclick={() => undefined} />
    <CiChip state="run" label="CI" counts={{ ok: 3, run: 2, queue: 1 }} onclick={() => undefined} />
    <CiChip state="fail" label="CI" counts={{ ok: 4, fail: 1, cancel: 1 }} onclick={() => undefined} />
    <CiChip state="wait" label="CI" counts={{ ok: 2, action: 1 }} onclick={() => undefined} />
    <CiChip state="run" label="CI" counts={{}} onclick={() => undefined} />
  </p>
</Story>

<Story name="Count" asChild>
  <p class="story-row"><Count value={1} /><Count value={12} /><Count value={120} /></p>
</Story>

<style>
  .story-row { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
</style>
