<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { ComponentProps } from "svelte";
  import ModelWindow from "../chat/ModelWindow.svelte";

  const CLAUDE: ComponentProps<typeof ModelWindow> = {
    tools: [{ value: "claude", label: "Claude Code" }, { value: "opencode", label: "opencode" }, { value: "codex", label: "Codex" }, { value: "qwen", label: "Qwen Code" }],
    tool: "claude", picked: "claude", model: "opus", effort: "high", tokens: 128_000,
    models: [{ value: "opus", label: "Opus" }, { value: "sonnet", label: "Sonnet" }, { value: "haiku", label: "Haiku" }, { value: "fable", label: "Fable" }],
    efforts: ["low", "medium", "high", "xhigh", "max"],
    onpick: () => undefined, onapply: () => undefined, onretry: () => undefined, onclose: () => undefined,
  };
  const MANY = ["large-4", "large-3", "small-4", "small-3"].flatMap((name) =>
    ["alpha", "beta", "gamma"].map((group) => ({ value: `${group}/${name}`, label: `${group}/${name}`, group }))).sort((a, b) => a.group.localeCompare(b.group));
  const OPENCODE = { picked: "opencode", models: MANY, efforts: ["low", "medium", "high"] };

  const { Story } = defineMeta({ title: "Console/Model of the chat", component: ModelWindow, parameters: { layout: "fullscreen" }, args: CLAUDE });
</script>

<script lang="ts">
  import { tick } from "svelte";

  /** Opens a list and, with `option`, takes one of it, as the user does. */
  const press = (list: string, option: string) => (node: HTMLElement) => {
    if (!list) return;
    void (async () => {
      node.querySelector<HTMLElement>(`[aria-haspopup=listbox][aria-label^="${list}"]`)?.click();
      await tick();
      if (option) [...node.querySelectorAll<HTMLElement>("[role=option]")].find((one) => one.textContent?.trim() === option)?.click();
    })();
  };
</script>

{#snippet stage(args: ComponentProps<typeof ModelWindow>, list = "", option = "")}
  <div class="column" {@attach press(list, option)}><ModelWindow {...args} /></div>
{/snippet}

<Story name="Opened">{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="List of harnesses">{#snippet template(args)}{@render stage(args, "Харнесс")}{/snippet}</Story>
<Story name="Another model picked">{#snippet template(args)}{@render stage(args, "Модель", "Sonnet")}{/snippet}</Story>
<Story name="Another harness picked" args={OPENCODE}>{#snippet template(args)}{@render stage(args, "Модель", "beta/large-4")}{/snippet}</Story>
<Story name="Another harness, its models" args={OPENCODE}>{#snippet template(args)}{@render stage(args, "Модель")}{/snippet}</Story>
<Story name="Another harness, loading" args={{ picked: "opencode", models: null }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Another harness, lists not loaded" args={{ picked: "opencode", models: null, error: "opencode models: exit code 1" }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Agent at work" args={{ busy: true }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Saving" args={{ ...OPENCODE, saving: true }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="No list of models, no effort" args={{ tool: "qwen", picked: "qwen", model: "", effort: "", models: [], efforts: null }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Loading" args={{ tools: null, models: null }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>
<Story name="Lists not loaded" args={{ tools: null, models: null, error: "HTTP 500" }}>{#snippet template(args)}{@render stage(args)}{/snippet}</Story>

<style>
  .column { position: relative; width: 760px; max-width: 100%; height: 560px; background: var(--surface); box-shadow: 0 0 0 1px var(--line); }
</style>
