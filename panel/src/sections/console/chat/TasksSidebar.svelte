<script lang="ts">
  import Icon from "../../../kit/Icon.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import type { BackgroundTask } from "./tasks.ts";

  interface Props {
    tasks: BackgroundTask[];
    onclose: () => void;
  }
  let { tasks, onclose }: Props = $props();
  let expanded = $state<string | null>(null);

  const kindLabel = (kind: BackgroundTask["kind"]) =>
    kind === "agent" ? T("Агент", "Agent") : kind === "shell" ? T("Консоль", "Shell") : T("Шаг", "Step");
  const statusLabel = (status: BackgroundTask["status"]) =>
    status === "running" ? T("выполняется", "running") : status === "pending" ? T("ожидает", "pending") : status === "error" ? T("ошибка", "failed") : T("готово", "done");

  function toggle(id: string): void {
    expanded = expanded === id ? null : id;
  }
</script>

<aside class="sidebar" aria-label={T("Фоновые задачи", "Background tasks")}>
  <div class="head">
    <span class="title">
      {T("Фоновые задачи", "Background tasks")}
      {#if tasks.length}<span class="count">{tasks.length}</span>{/if}
    </span>
    <button type="button" class="close" onclick={onclose} aria-label={T("Скрыть фоновые задачи", "Hide background tasks")}
      title={T("Скрыть боковую панель", "Hide side panel")}><Icon name="close" size={14} /></button>
  </div>

  {#if tasks.length}
    <ul class="list">
      {#each tasks as item (item.id)}
        {const open = $derived(expanded === item.id)}
        <li class={["item", item.status, { open }]}>
          <button type="button" class="row" aria-expanded={item.output ? open : undefined} onclick={() => item.output && toggle(item.id)} disabled={!item.output}>
            <span class="glyph" aria-hidden="true" title={kindLabel(item.kind)}>
              {#if item.kind === "shell"}
                <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round">
                  <rect x="2" y="3" width="12" height="10" rx="2" />
                  <path d="M5 6.5 7 8l-2 1.5M8.5 9.5H11" />
                </svg>
              {:else if item.kind === "agent"}
                <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round">
                  <rect x="3" y="4" width="10" height="8" rx="2" />
                  <path d="M8 2v2M6.2 8h.01M9.8 8h.01M6.5 10.2h3" />
                </svg>
              {:else}
                <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round">
                  <path d="M3 4.5h10M3 8h10M3 11.5h6" />
                </svg>
              {/if}
            </span>
            <span class="info">
              <span class="name">{item.title}</span>
              <span class="meta">
                <span class="kind">{kindLabel(item.kind)}</span>
                <span class="sep">·</span>
                <span class="state">{statusLabel(item.status)}</span>
                {#if item.subtitle}<span class="sep">·</span><span class="sub">{item.subtitle}</span>{/if}
              </span>
            </span>
            <span class={["status", item.status]} title={statusLabel(item.status)} aria-hidden="true">
              {#if item.status === "running"}
                <svg class="spin" viewBox="0 0 16 16" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round">
                  <circle cx="8" cy="8" r="5" opacity="0.25" />
                  <path d="M8 3a5 5 0 0 1 5 5" />
                </svg>
              {:else if item.status === "pending"}
                <svg viewBox="0 0 16 16" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.5">
                  <circle cx="8" cy="8" r="4.5" />
                </svg>
              {:else if item.status === "error"}
                <svg viewBox="0 0 16 16" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round">
                  <path d="M4.5 4.5 11.5 11.5M11.5 4.5l-7 7" />
                </svg>
              {:else}
                <svg viewBox="0 0 16 16" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round">
                  <path d="M3.5 8.5 6.5 11.5 12.5 5" />
                </svg>
              {/if}
            </span>
          </button>
          {#if open && item.output}
            <pre class="out">{item.output}</pre>
          {/if}
        </li>
      {/each}
    </ul>
  {:else}
    <div class="empty">
      <div class="empty-title">{T("Фоновых задач нет", "No background tasks")}</div>
      <p>{T("Здесь появятся запущенные субагенты и фоновые команды этой сессии.", "Running subagents and background commands of this session will appear here.")}</p>
    </div>
  {/if}
</aside>

<style>
  .sidebar {
    flex: none; width: 280px; display: flex; flex-direction: column; min-height: 0;
    background: var(--surface); border-left: 1px solid var(--rule);
  }
  .head {
    flex: none; display: flex; align-items: center; gap: 6px; height: 34px; padding: 0 8px 0 12px;
    border-bottom: 1px solid var(--line);
  }
  .title { display: inline-flex; align-items: center; gap: 6px; font-size: 12px; font-weight: 600; color: var(--ink); min-width: 0; }
  .count { color: var(--faint); font-weight: 500; font-variant-numeric: tabular-nums; }
  .close {
    margin-left: auto; flex: none; display: flex; align-items: center; justify-content: center; width: 24px; height: 24px;
    padding: 0; border: 0; border-radius: 5px; background: transparent; color: var(--muted); cursor: pointer;
  }
  .close:hover { background: var(--ghost-hover); color: var(--ink); }

  .list { flex: 1; min-height: 0; overflow: auto; list-style: none; margin: 0; padding: 8px; display: flex; flex-direction: column; gap: 6px; }
  .item { border: 1px solid var(--line); border-radius: 8px; background: var(--surface-2); overflow: hidden; }
  .item.done { background: var(--surface); }
  .row {
    width: 100%; display: flex; align-items: flex-start; gap: 8px; padding: 8px 10px; border: 0; background: transparent;
    text-align: left; font: inherit; color: var(--ink-2); cursor: pointer;
  }
  .row:disabled { cursor: default; }
  .row:not(:disabled):hover { background: var(--ghost-hover); }
  .glyph { flex: none; display: flex; align-items: center; justify-content: center; margin-top: 2px; color: var(--muted); }
  .status { flex: none; display: flex; align-items: center; justify-content: center; margin-top: 2px; color: var(--faint); }
  .status.running { color: var(--ink-2); }
  .status.error { color: var(--ink); }
  .spin { animation: spin 1.1s linear infinite; }

  .info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
  .name { font-size: 12.5px; font-weight: 550; line-height: 1.35; color: var(--ink); overflow-wrap: anywhere; }
  .item.done .name { font-weight: 500; color: var(--ink-2); }
  .meta { display: flex; flex-wrap: wrap; align-items: center; gap: 0 4px; font-size: 11px; color: var(--muted); }
  .sep { color: var(--faint); }
  .sub { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; max-width: 100%; color: var(--faint); }

  .out {
    margin: 0; padding: 8px 10px; max-height: 180px; overflow: auto; border-top: 1px solid var(--line);
    background: var(--surface); color: var(--ink-2); font-family: var(--mono); font-size: 11px; line-height: 1.45; white-space: pre-wrap; word-break: break-word;
  }

  .empty {
    flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 6px;
    padding: 24px 16px; text-align: center; color: var(--muted);
  }
  .empty-title { font-size: 13px; font-weight: 600; color: var(--ink-2); }
  .empty p { margin: 0; font-size: 12px; line-height: 1.45; max-width: 220px; }

  @keyframes spin {
    to { transform: rotate(360deg); }
  }
</style>
