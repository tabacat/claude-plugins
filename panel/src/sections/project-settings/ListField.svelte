<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Icon from "../../kit/Icon.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import type { Config } from "./config.svelte.ts";
  import type { ConfigField } from "./types.ts";

  /** A list of lines: commands or paths. */
  let { config, field }: { config: Config; field: ConfigField } = $props();
  const { key, empty, placeholder, max } = $derived(field.controls[0]!);
  const lines = $derived((config.value(key) as string[] | null) ?? []);
  const typed = $derived(config.typed[key] ?? "");
  let input: HTMLInputElement;

  function add(): void {
    const line = typed.trim();
    if (!line) return;
    if (!lines.includes(line)) config.set(key, [...lines, line]);
    config.typed[key] = "";
    input.focus();
  }

  function remove(line: string): void {
    config.set(key, lines.filter((other) => other !== line));
    input.focus();
  }

  function keydown(event: KeyboardEvent): void {
    if (event.key !== "Enter") return;
    event.preventDefault();
    add();
  }
</script>

<div class="list">
  {#if lines.length}
    <ul class={{ two: lines.length > 8 }}>
      {#each lines as line, index (index)}
        <li><code>{line}</code><Button variant="icon" class="remove" aria-label={T("Удалить ", "Remove ") + line} onclick={() => remove(line)}><Icon name="close" size={12} /></Button></li>
      {/each}
    </ul>
  {:else}
    <p>{empty}</p>
  {/if}
  <div class="add">
    <input type="text" {placeholder} maxlength={max} spellcheck="false" autocomplete="off" aria-label={field.label} value={typed} bind:this={input}
      oninput={(event) => (config.typed[key] = event.currentTarget.value)} onkeydown={keydown} />
    <Button disabled={!typed.trim()} onclick={add}>{T("Добавить", "Add")}</Button>
  </div>
</div>

<style>
  .list { margin-top: 8px; display: flex; flex-direction: column; gap: 4px; max-width: 640px; }
  ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
  .two { display: grid; grid-template-columns: 1fr 1fr; }
  li { display: flex; align-items: center; gap: 8px; min-height: 30px; padding: 0 4px 0 10px; border-radius: 6px; background: var(--row-soft); }
  code { flex: 1; min-width: 0; font-size: 12.5px; overflow-wrap: anywhere; padding: 5px 0; }
  li :global(.remove) { flex: none; width: 26px; height: 26px; min-height: 0; padding: 0; }
  li :global(.remove:hover) { background: var(--fail-soft); color: var(--fail); }
  p { margin: 0; font-size: 13px; color: var(--faint); padding: 4px 0; }
  .add { display: flex; gap: 8px; margin-top: 4px; }
  input { flex: 1; height: 32px; padding: 0 10px; min-width: 0; font-family: var(--mono); font-size: 12.5px; }
</style>
