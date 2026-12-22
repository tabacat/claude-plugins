<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../lib/lang.svelte.ts";
  import Button from "./Button.svelte";
  import Icon from "./Icon.svelte";

  const { Story } = defineMeta({ title: "Kit/Button", component: Button });
  const VARIANTS = ["secondary", "primary", "danger", "ghost", "quiet", "link"] as const;
</script>

{#snippet row(size: "m" | "s", disabled: boolean)}
  <p class="story-row">
    {#each VARIANTS as variant (variant)}<Button {variant} {size} {disabled}>{variant}</Button>{/each}
    <Button variant="icon" {disabled} aria-label={T("Закрыть", "Close")}><Icon name="close" /></Button>
  </p>
{/snippet}

<Story name="Variants" asChild>
  {@render row("m", false)}
  {@render row("s", false)}
</Story>

<Story name="Disabled" asChild>
  {@render row("m", true)}
  {@render row("s", true)}
</Story>

<style>
  .story-row { display: flex; align-items: center; gap: 10px; }
</style>
