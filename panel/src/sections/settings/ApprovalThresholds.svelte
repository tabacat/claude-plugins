<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import type { LimitsApproval } from "./types.ts";

  /** From what use of a window the agents of its subscription wait for the user. A window without a value never stops them. */
  interface Props {
    /** Undefined: not loaded. */
    values: LimitsApproval | undefined;
    save: (provider: string, window: string, percent: number | null) => void;
  }
  let { values, save }: Props = $props();

  const PERCENTS = [50, 55, 60, 65, 70, 75, 80, 85, 90, 95];
  const PROVIDERS = [
    { id: "claude", name: "Claude", windows: ["five_hour", "week"] },
    { id: "opencode", name: "opencode", windows: ["five_hour", "week", "month"] },
    { id: "codex", name: "Codex", windows: ["five_hour", "week"] },
  ];
  const label = $derived<Record<string, string>>({ five_hour: T("5 часов", "5 hours"), week: T("неделя", "week"), month: T("месяц", "month") });
  /** A value that was written into the file by hand stays in the list. */
  const options = (value: number | undefined) =>
    value === undefined || PERCENTS.includes(value) ? PERCENTS : [...PERCENTS, value].sort((a, b) => a - b);
</script>

<div class="rows">
  {#each PROVIDERS as { id, name, windows } (id)}
    <div class="row" role="group" aria-label={T(`Порог разрешения: ${name}`, `Permission threshold: ${name}`)}>
      <span class="name">{name}</span>
      {#each windows as window (window)}
        {const value = $derived(values?.[id]?.[window] ?? undefined)}
        <label>
          <span>{label[window]}</span>
          <select value={String(value ?? "")} disabled={!values} onchange={({ currentTarget }) => save(id, window, currentTarget.value ? Number(currentTarget.value) : null)}>
            <option value="">{T("выкл.", "off")}</option>
            {#each options(value) as percent (percent)}<option value={String(percent)}>{percent} %</option>{/each}
          </select>
        </label>
      {/each}
    </div>
  {/each}
  <p>{T("Задачи, чей агент работает на этой подписке, начатый ход закончат, а новый не начнут, пока вы не нажмёте «Разрешить работу». Сброс окна паузу не снимает. Запуск opencode без указанной модели считается работой на opencode Go, когда задан ключ.",
    "Tasks whose agent runs on this subscription finish the turn that runs and start no new one until you press “Allow the work”. The reset of the window does not end the pause. A run of opencode without a named model counts as opencode Go when the key is set.")}</p>
</div>

<style>
  .rows { display: flex; flex-direction: column; gap: 8px; }
  .row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 18px; }
  .name { width: 76px; font-size: 13px; color: var(--ink-2); }
  label { display: inline-flex; align-items: center; gap: 8px; font-size: 13px; color: var(--ink-2); }
  select { width: 86px; height: 34px; padding: 0 10px; }
  p { font-size: 12.5px; line-height: 1.45; color: var(--muted); margin: 0; }
</style>
