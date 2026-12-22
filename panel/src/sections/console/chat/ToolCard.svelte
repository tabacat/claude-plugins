<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import Glyph from "../Glyph.svelte";
  import Dots from "./Dots.svelte";
  import { toolArgument } from "./feed.ts";
  import type { ToolEvent } from "./types.ts";

  /** A call of a tool and its result. A long output opens at its end; `whole` shows all of it. */
  interface Props {
    tool: ToolEvent;
    open: boolean;
    whole: boolean;
    ontoggle: () => void;
    onwhole: () => void;
  }
  let { tool, open, whole, ontoggle, onwhole }: Props = $props();
  const TAIL = 400;
  const diff = $derived(tool.diff ?? []);
  const output = $derived(tool.output ?? "");
  /** The title of a command can be its description: then the open card shows the command. */
  const command = $derived(typeof tool.input?.command === "string" && tool.input.command !== tool.title ? tool.input.command : "");
  const firstLine = $derived(output.split("\n").find((line) => line.trim()) ?? "");
  const lines = $derived(open ? output.replace(/\n$/, "").split("\n") : []);
  const cut = $derived(lines.length > TAIL && !whole);
  const sum = (key: "added" | "removed") => diff.reduce((all, file) => all + (file[key] || 0), 0);

  const lineKind = (line: string): string => (line.startsWith("+") ? "added" : line.startsWith("-") ? "removed" : line.startsWith("@@") ? "place" : "");
</script>

<div class={["card", { open, failed: tool.status === "error" }]}>
  <button type="button" class="head" aria-expanded={open} onclick={ontoggle}>
    <span class="chevron"><Glyph name="unfold" /></span>
    <span class="name">{tool.name || T("Команда", "Command")}</span>
    <code>{toolArgument(tool)}</code>
    {#if tool.status === "running"}<Dots label={T("идёт", "running")} />{/if}
    <span class="side">
      {#if diff.length}<span class="plus">+{sum("added")}</span>{" "}<span class="minus">−{sum("removed")}</span>{:else}{firstLine}{/if}
    </span>
  </button>
  {#if open}
    <div class="body">
      {#if command}<pre class="command">{command}</pre>{/if}
      {#if diff.length}
        {#each diff as file, i (i)}
          <div class="path">{file.path}</div>
          {#if file.patch}<pre class="diff">{#each file.patch.replace(/\n$/, "").split("\n") as line, n (n)}{#if n}{"\n"}{/if}<span class={lineKind(line)}>{line}</span>{/each}</pre>{/if}
        {/each}
      {:else if !output.trim()}
        <div class="none">{T("без вывода", "no output")}</div>
      {:else}
        {#if cut}
          <button type="button" class="all" onclick={onwhole}>{T(`показать всё (${lines.length} строк)`, `show all (${lines.length} lines)`)}</button>
        {/if}
        <pre>{(cut ? lines.slice(-TAIL) : lines).join("\n")}</pre>
      {/if}
    </div>
  {/if}
</div>

<style>
  .card { flex: none; margin-left: 30px; background: var(--surface); border-radius: 8px; box-shadow: 0 0 0 1px var(--line-strong); overflow: hidden; }
  .failed { box-shadow: 0 0 0 1px var(--fail-line); }
  button { font: inherit; color: var(--ink); cursor: pointer; }
  .head {
    display: flex; align-items: center; gap: 8px; width: 100%; min-height: 32px; padding: 0 10px; border: 0; background: transparent; font-size: 12.5px;
    line-height: normal; text-align: left;
  }
  .head:hover { background: var(--soft-hover); }
  .head:focus-visible { outline-offset: -2px; }
  .chevron { display: inline-flex; color: var(--muted); transition: transform .12s; }
  .open .chevron { transform: rotate(90deg); }
  .name { flex: none; font-weight: 600; }
  code, .side { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font: 12px/1.4 "JetBrains Mono", var(--mono); }
  code { flex: 1; min-width: 0; color: var(--ink-2); }
  .side { flex: none; max-width: 40%; color: var(--muted); }
  .plus { color: var(--ok-text); }
  .minus { color: var(--fail-text); }
  .body { border-top: 1px solid var(--line); max-height: 420px; overflow: auto; }
  pre { margin: 0; padding: 8px 10px; font: 12px/1.45 "JetBrains Mono", var(--mono); white-space: pre; color: var(--ink); }
  .command { color: var(--ink-2); background: var(--surface-2); border-bottom: 1px solid var(--line); white-space: pre-wrap; overflow-wrap: anywhere; }
  .diff span { display: inline-block; min-width: 100%; }
  .added { color: var(--ok-text); background: var(--ok-fill); }
  .removed { color: var(--fail-text); background: var(--fail-fill); }
  .place { color: var(--muted); }
  .path { padding: 6px 10px 0; font: 600 12px/1.4 "JetBrains Mono", var(--mono); color: var(--ink-2); }
  .none { padding: 8px 10px; color: var(--muted); font-size: 12.5px; }
  .all { margin: 6px 10px 0; min-height: 24px; padding: 0 8px; font-size: 12px; font-weight: 500; line-height: 1; border: 1px solid var(--line-strong); border-radius: 8px; background: var(--surface); }
  .all:hover { background: var(--surface-2); }
</style>
