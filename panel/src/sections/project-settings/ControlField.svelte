<script lang="ts">
  import Choices from "../../kit/Choices.svelte";
  import Switch from "../../kit/Switch.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import type { Config } from "./config.svelte.ts";
  import type { Control } from "./types.ts";

  let { config, control, label }: { config: Config; control: Control; label: string } = $props();
  const value = $derived(config.value(control.key));
  const name = $derived(label + (control.cap ? ` — ${control.cap}` : ""));

  /** The field of a number while it is edited: a number that is not complete yet stays in it. */
  let text = $state<string | null>(null);
  const shown = $derived(text ?? String(value ?? ""));

  function type(typed: string): void {
    text = typed;
    const number = Number(typed);
    // The service refuses what is not a whole number, and says it at this option.
    config.set(control.key, typed.trim() !== "" && Number.isInteger(number) ? number : typed);
  }
</script>

<div class={["control", { wide: !["seg", "num", "bool"].includes(control.kind) }]} style:--w="{control.width ?? 320}px">
  {#if control.cap && control.kind !== "bool"}<span class="cap">{control.cap}</span>{/if}
  {#if control.kind === "seg"}
    <Choices label={name} options={(control.choices ?? []).map((choice) => ({ value: JSON.stringify(choice.value), label: choice.label }))} value={JSON.stringify(value ?? null)}
      onchange={(next) => config.set(control.key, JSON.parse(next))} />
  {:else if control.kind === "num"}
    <input type="number" class={["number", shown.length > 4 && "long"]} step="1" min={control.min} aria-label={name} value={shown}
      oninput={(event) => type(event.currentTarget.value)} onblur={() => (text = null)} />
    {#if control.unit}<span class="unit">{control.unit}</span>{/if}
  {:else if control.kind === "bool"}
    <Switch checked={!!value} label={name} onchange={(next) => config.set(control.key, next)} />
    <span class="word">{value ? T("Включено", "On") : T("Выключено", "Off")}</span>
  {:else}
    <input type="text" class={{ mono: control.mono }} placeholder={control.placeholder} maxlength={control.max} spellcheck="false" autocomplete="off" aria-label={name}
      value={String(value ?? "")} oninput={(event) => config.set(control.key, event.currentTarget.value)} />
  {/if}
</div>

<style>
  .control { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; min-width: 0; }
  .wide { flex: 1 1 var(--w); max-width: var(--w); }
  .wide input { flex: 1; width: 100%; }
  .cap { font-size: 12.5px; color: var(--muted); white-space: nowrap; }
  input { height: 32px; padding: 0 10px; min-width: 0; }
  .mono { font-family: var(--mono); font-size: 12.5px; }
  .number { width: 84px; font-variant-numeric: tabular-nums; }
  .long { width: 120px; }
  .unit { font-size: 13px; color: var(--muted); white-space: nowrap; }
  .word { font-size: 13px; color: var(--ink-2); }
</style>
