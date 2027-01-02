<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import type { Chat } from "./chat.svelte.ts";
  import { kilo, WARN } from "./context.ts";
  import { modelParts, totals } from "./feed.ts";

  /** The model, the context, the cost and the id of the session. `modelButton`, `contextButton`: the focus returns to them. */
  interface Props {
    chat: Chat;
    modelButton: HTMLButtonElement | undefined;
    contextButton: HTMLButtonElement | undefined;
    tasksCount?: number;
    tasksRunning?: number;
    tasksOpen?: boolean;
    onToggleTasks?: () => void;
  }
  let { chat, modelButton = $bindable(), contextButton = $bindable(), tasksCount = 0, tasksRunning = 0, tasksOpen = false, onToggleTasks }: Props = $props();
  // The user can always change the model of his chat back, so its button has a text also for the default one.
  const model = $derived.by(() => {
    const { model, effort } = modelParts(chat.events, chat.status);
    return [model || (chat.ownsModel ? T("модель по умолчанию", "default model") : ""), effort].filter(Boolean).join(" · ");
  });
  const sums = $derived(totals(chat.events));
  const spent = $derived([
    sums.cost ? `$${sums.cost.toFixed(sums.cost < 1 ? 3 : 2)}` : "",
    sums.tokens ? `${kilo(sums.tokens)} ${T("токенов", "tokens")}` : "",
  ].filter(Boolean).join(" · "));
  const context = $derived(chat.context);
  const percent = $derived(context?.percent ?? null);
</script>

{#if model || context || spent || chat.sid || onToggleTasks}
  <div class="footer">
    {#if chat.switchesModel}
      <button type="button" aria-haspopup="dialog" aria-expanded={chat.modelOpen} bind:this={modelButton} onclick={() => chat.toggleModel()}
        title={T("Сменить модель и effort этого чата", "Change the model and the effort of this chat")}>{model}</button>
    {:else if model}<span>{model}</span>{/if}
    {#if context}
      <button type="button" class={{ warn: (percent ?? 0) >= WARN }} aria-haspopup="dialog" aria-expanded={chat.contextOpen} bind:this={contextButton}
        onclick={() => chat.toggleContext()} title={T("Что сейчас в контексте сессии", "What is in the context of the session now")}>
        {#if percent !== null}<span class="bar" aria-hidden="true"><i style:width="{Math.min(percent, 100)}%"></i></span>{/if}
        {context.used === null ? T("контекст сжат", "context compacted") : T("контекст ", "context ") + (percent === null ? kilo(context.used) : `${percent}%`)}
      </button>
      <span title={T("Сколько раз контекст этой сессии сжимался в сводку", "How many times the context of this session was compacted into a summary")}>
        {T(`сжатий: ${context.compactions}`, `compactions: ${context.compactions}`)}
      </span>
    {/if}
    {#if spent}<span>{spent}</span>{/if}
    {#if onToggleTasks}
      <button type="button" class="tasks-btn" aria-expanded={tasksOpen} onclick={onToggleTasks}
        title={T("Показать или скрыть фоновые задачи сессии", "Show or hide background tasks of the session")}>
        {tasksRunning > 0
          ? T(`фоновых задач: ${tasksRunning}`, `${tasksRunning} background`)
          : tasksCount > 0
            ? T(`фоновые задачи (${tasksCount})`, `background tasks (${tasksCount})`)
            : T("фоновые задачи", "background tasks")}
      </button>
    {/if}
    {#if chat.sid}<span class="sid">{chat.sid}</span>{/if}
  </div>
{/if}

<style>
  .footer { display: flex; flex-wrap: wrap; align-items: center; gap: 2px 12px; padding: 0 16px 8px; font-size: 11.5px; color: var(--muted); }
  .sid { margin-left: auto; font-family: "JetBrains Mono", var(--mono); }
  button {
    display: inline-flex; align-items: center; gap: 6px; height: 22px; padding: 0 7px; margin: 0 -7px; border: 1px solid transparent; border-radius: 6px;
    background: transparent; color: var(--ink-2); font: inherit; line-height: normal; white-space: nowrap; cursor: pointer;
  }
  button:hover { background: var(--soft-hover); }
  button[aria-expanded="true"] { background: var(--step); border-color: var(--line-strong); }
  .bar { width: 28px; height: 5px; border-radius: 3px; background: var(--rule); overflow: hidden; }
  .bar i { display: block; height: 100%; background: var(--ctx-msg); }
  .warn { color: var(--w-wait); }
  .warn .bar i { background: var(--wait-ring); }
  :global([data-phone]) .footer { padding-bottom: 2px; font-size: 12px; }
  :global([data-phone]) .sid { display: none; }
  :global([data-phone]) button { height: auto; min-height: var(--tap); max-width: calc(100% + 14px); white-space: normal; text-align: left; }
</style>
