<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { ComponentProps } from "svelte";
  import ModelWindow from "../chat/ModelWindow.svelte";

  const CLAUDE: ComponentProps<typeof ModelWindow> = {
    tool: "Claude Code", model: "opus", effort: "high", tokens: 128_000,
    models: [{ value: "opus", label: "Opus" }, { value: "sonnet", label: "Sonnet" }, { value: "haiku", label: "Haiku" }, { value: "fable", label: "Fable" }],
    efforts: ["low", "medium", "high", "xhigh", "max"],
    onapply: () => undefined, onretry: () => undefined, onclose: () => undefined,
  };
  const MANY = ["large-4", "large-3", "small-4", "small-3"].flatMap((name) =>
    ["alpha", "beta", "gamma"].map((group) => ({ value: `${group}/${name}`, label: `${group}/${name}`, group }))).sort((a, b) => a.group.localeCompare(b.group));

  const { Story } = defineMeta({ title: "Console/Model of the chat", component: ModelWindow, parameters: { layout: "fullscreen" }, args: CLAUDE });
</script>

<script lang="ts">
  /** A press on a choice, as the user makes it: then the window shows the warning. */
  const press = (label: string) => (node: HTMLElement) => {
    [...node.querySelectorAll<HTMLElement>("[role=radio]")].find((radio) => radio.textContent === label)?.click();
  };
</script>

{#snippet stage(args: ComponentProps<typeof ModelWindow>, pick = "")}
  <div class="column" {@attach press(pick)}><ModelWindow {...args} /></div>
{/snippet}

<Story name="Opened">{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Another model picked">{#snippet template(args)}{@render stage(args, "Sonnet")}{/snippet}</Story>
<Story name="Agent at work" args={{ busy: true }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Saving" args={{ saving: true }}>{#snippet template(args)}{@render stage(args, "Sonnet")}{/snippet}</Story>
<Story name="Many models" args={{ tool: "opencode", model: "beta/large-4", effort: "", models: MANY, efforts: ["low", "medium", "high"] }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="No list of models, no effort" args={{ tool: "Qwen Code", model: "", effort: "", models: [], efforts: null }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Loading" args={{ tool: "", models: null }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Lists not loaded" args={{ tool: "", models: null, error: "HTTP 500" }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>

<style>
  .column { position: relative; width: 760px; max-width: 100%; height: 560px; background: var(--surface); box-shadow: 0 0 0 1px var(--line); }
</style>
