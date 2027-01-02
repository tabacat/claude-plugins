<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import type { LimitsApproval, LimitsProviderMeta } from "./types.ts";

  /** From what use of a window the agents of its subscription wait for the user. A window without a value never stops them. */
  interface Props {
    /** Undefined: not loaded. */
    values: LimitsApproval | undefined;
    /** Dynamic providers and windows from `get_machine_settings`. */
    providers?: LimitsProviderMeta[];
    save: (provider: string, window: string, percent: number | null) => void;
  }
  let { values, providers = [], save }: Props = $props();

  const PERCENTS = [50, 55, 60, 65, 70, 75, 80, 85, 90, 95];
  /** A value that was written into the file by hand stays in the list. */
  const options = (value: number | undefined) =>
    value === undefined || PERCENTS.includes(value) ? PERCENTS : [...PERCENTS, value].sort((a, b) => a - b);
</script>

<div class="rows">
  {#each providers as { id, name, windows } (id)}
    <div class="row" role="group" aria-label={T(`Порог разрешения: ${name}`, `Permission threshold: ${name}`)}>
      <span class="name">{name}</span>
      {#each windows as window (window.id)}
        {const value = $derived(values?.[id]?.[window.id] ?? undefined)}
        <label>
          <span>{window.label}</span>
          <select value={String(value ?? "")} disabled={!values} onchange={({ currentTarget }) => save(id, window.id, currentTarget.value ? Number(currentTarget.value) : null)}>
            <option value="">{T("выкл.", "off")}</option>
            {#each options(value) as percent (percent)}<option value={String(percent)}>{percent} %</option>{/each}
          </select>
        </label>
      {/each}
    </div>
  {/each}
  <p>{T("Новые ходы ждут разрешения; сброс окна паузу не снимает.",
    "New turns wait for permission; window reset does not lift the pause.")}</p>
</div>

<style>
  .rows { display: flex; flex-direction: column; gap: 8px; }
  .row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 18px; }
  .name { width: 175px; font-size: 13px; color: var(--ink-2); }
  label { display: inline-flex; align-items: center; gap: 8px; font-size: 13px; color: var(--ink-2); }
  select { width: 86px; height: 34px; padding: 0 10px; }
  p { font-size: 12.5px; line-height: 1.45; color: var(--muted); margin: 0; }
</style>
