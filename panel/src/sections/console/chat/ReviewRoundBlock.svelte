<script lang="ts">
  import { T, pl, plRu } from "../../../lib/lang.svelte.ts";
  import Markdown from "./Markdown.svelte";
  import ReviewThread from "./ReviewThread.svelte";
  import type { ReviewRoundData, ReviewRoundStatus } from "./reviewTypes.ts";

  let {
    round,
    loading = false,
    error = null,
    refreshing = false,
    onlink = () => {},
    onrefresh,
    onopensession,
  }: {
    round: ReviewRoundData | null;
    loading?: boolean;
    error?: string | null;
    refreshing?: boolean;
    onlink?: (href: string, outside: boolean) => void;
    onrefresh?: () => void;
    onopensession?: (sid: string) => void;
  } = $props();

  let showResolved = $state(false);

  const openThreads = $derived(round ? round.threads.filter((t) => !t.is_resolved) : []);
  const resolvedThreads = $derived(round ? round.threads.filter((t) => t.is_resolved) : []);
  const isLive = $derived(round?.status === "running" || round?.status === "waiting_ci");
  const info = $derived(round ? statusInfo(round.status) : null);

  function statusInfo(status: ReviewRoundStatus): { label: string; tone: string } {
    switch (status) {
      case "running":
        return { label: T("Идёт ревью…", "Reviewing…"), tone: "run" };
      case "waiting_ci":
        return { label: T("Ждёт CI…", "Waiting for CI…"), tone: "run" };
      case "changes_requested":
        return { label: T("Нужны правки", "Changes requested"), tone: "wait" };
      case "approved":
        return { label: T("Одобрено", "Approved"), tone: "ok" };
      case "merged":
        return { label: T("Одобрено и смержено", "Approved & merged"), tone: "merged" };
      case "human_input":
        return { label: T("Ждёт человека", "Human input"), tone: "goal" };
      case "ci_failed":
        return { label: T("CI упал", "CI failed"), tone: "fail" };
      case "merge_conflict":
        return { label: T("Конфликт слияния", "Merge conflict"), tone: "fail" };
      case "limit_reached":
        return { label: T("Лимит раундов", "Round limit"), tone: "fail" };
      case "paused":
        return { label: T("На паузе", "Paused"), tone: "wait" };
      case "blocked":
        return { label: T("Заблокировано", "Blocked"), tone: "fail" };
      case "error":
        return { label: T("Ошибка ревью", "Review error"), tone: "fail" };
    }
  }

  function shortTime(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return "";
    return d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  }

  function resolvedToggleText(n: number, shown: boolean): string {
    if (shown) {
      return T("Скрыть решённые треды", "Hide resolved threads");
    }
    return T(
      `Показать ${n} ${plRu(n, "решённый тред", "решённых треда", "решённых тредов")}`,
      `Show ${n} resolved ${pl(n, "thread", "threads")}`,
    );
  }
</script>

<section class={["review-block", { live: isLive }]}>
  {#if loading}
    <div class="state loading">
      <span class="pulse" aria-hidden="true"></span>
      <span>{T("Загружаем данные ревью…", "Loading review data…")}</span>
    </div>
  {:else if error}
    <div class="state error">
      <span class="err-text">{error}</span>
      {#if onrefresh}
        <button type="button" class="btn" onclick={onrefresh}>{T("Повторить", "Retry")}</button>
      {/if}
    </div>
  {:else if round && info}
    <header class="bar">
      <div class="title-group">
        <span class={["dot", info.tone, { pulse: isLive }]} aria-hidden="true"></span>
        <span class="title">
          {T(`Ревью · раунд ${round.round}`, `Review · round ${round.round}`)}{#if round.max_rounds}<span class="of">/{round.max_rounds}</span>{/if}
        </span>
        <span class={["pill", info.tone]}>{info.label}</span>
        {#if openThreads.length > 0 || resolvedThreads.length > 0}
          <span class="counts">
            {#if openThreads.length > 0}
              <span class="c-open">{T(`${openThreads.length} открыт.`, `${openThreads.length} open`)}</span>
            {/if}
            {#if openThreads.length > 0 && resolvedThreads.length > 0}
              <span class="sep">·</span>
            {/if}
            {#if resolvedThreads.length > 0}
              <span class="c-ok">{T(`${resolvedThreads.length} решено`, `${resolvedThreads.length} resolved`)}</span>
            {/if}
          </span>
        {/if}
      </div>

      <div class="actions">
        {#if shortTime(round.at)}
          <span class="time">{shortTime(round.at)}</span>
        {/if}
        {#if onrefresh}
          <button
            type="button"
            class="icon-btn"
            disabled={refreshing}
            title={T("Обновить треды с GitHub", "Refresh threads from GitHub")}
            onclick={onrefresh}
          >{refreshing ? "…" : "↻"}</button>
        {/if}
        {#if round.reviewer_sid && onopensession}
          <button type="button" class="btn" onclick={() => onopensession(round.reviewer_sid!)}>
            {T("Сессия ревьюера", "Reviewer session")}
          </button>
        {/if}
        {#if round.pr && round.pr_url}
          <a
            class="btn link"
            href={round.pr_url}
            rel="noopener noreferrer"
            onclick={(event) => {
              event.preventDefault();
              onlink(round.pr_url!, event.ctrlKey || event.metaKey);
            }}
          >PR #{round.pr} ↗</a>
        {/if}
      </div>
    </header>

    {#if round.activity}
      <div class="activity">{round.activity}</div>
    {/if}

    {#if round.summary}
      <div class="summary">
        <Markdown text={round.summary} {onlink} />
      </div>
    {/if}

    {#if round.message}
      <div class="notice">{round.message}</div>
    {/if}

    {#if openThreads.length > 0}
      <div class="threads">
        {#each openThreads as thread (thread.id)}
          <ReviewThread {thread} initialOpen={true} {onlink} />
        {/each}
      </div>
    {/if}

    {#if resolvedThreads.length > 0}
      <div class="resolved-group">
        <button type="button" class="resolved-toggle" onclick={() => (showResolved = !showResolved)}>
          <span>{showResolved ? "▾" : "▸"}</span>
          <span>{resolvedToggleText(resolvedThreads.length, showResolved)}</span>
        </button>
        {#if showResolved}
          <div class="threads">
            {#each resolvedThreads as thread (thread.id)}
              <ReviewThread {thread} initialOpen={false} {onlink} />
            {/each}
          </div>
        {/if}
      </div>
    {/if}

    {#if round.general_comments && round.general_comments.length > 0}
      <div class="general">
        <div class="general-title">{T("Общие замечания", "General comments")}</div>
        {#each round.general_comments as item, i (i)}
          <div class="general-item">
            {#if item.file}
              <code class="file-ref">{item.file}{#if item.line}:{item.line}{/if}</code>
            {/if}
            <Markdown text={item.text} {onlink} />
          </div>
        {/each}
      </div>
    {/if}

    {#if !isLive && openThreads.length === 0 && resolvedThreads.length === 0 && !round.summary && !round.message && (!round.general_comments || round.general_comments.length === 0)}
      <div class="empty">
        {T("Замечаний и тредов в этом раунде нет.", "No review threads or findings in this round.")}
      </div>
    {/if}
  {:else}
    <div class="empty">
      {T("Ревью для этой задачи ещё не запускалось.", "Review has not started for this task yet.")}
    </div>
  {/if}
</section>

<style>
  .review-block {
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 10px 12px;
    border-radius: 12px;
    background: var(--surface-2);
    box-shadow: 0 0 0 1px var(--line);
  }
  .review-block.live {
    background: var(--live-bg);
    box-shadow: 0 0 0 1px var(--live-line);
  }
  .bar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    flex-wrap: wrap;
  }
  .title-group,
  .actions {
    display: flex;
    align-items: center;
    gap: 6px;
    flex-wrap: wrap;
  }
  .dot {
    width: 8px;
    height: 8px;
    border-radius: 50%;
    flex-shrink: 0;
    background: var(--role-reviewer);
  }
  .dot.run {
    background: var(--run);
  }
  .dot.ok {
    background: var(--w-done);
  }
  .dot.merged {
    background: var(--w-merged);
  }
  .dot.wait {
    background: var(--w-wait);
  }
  .dot.fail {
    background: var(--w-fail);
  }
  .dot.goal {
    background: var(--goal);
  }
  .pulse {
    width: 8px;
    height: 8px;
    border-radius: 50%;
    background: var(--run);
    box-shadow: 0 0 0 3px var(--pulse);
    display: inline-block;
  }
  .title {
    font-size: 13px;
    font-weight: 600;
    color: var(--ink);
  }
  .of {
    color: var(--muted);
    font-weight: 500;
  }
  .pill {
    font-size: 11px;
    font-weight: 600;
    line-height: 1.3;
    padding: 2px 8px;
    border-radius: 999px;
  }
  .pill.run {
    background: var(--live-bg);
    color: var(--run);
    box-shadow: 0 0 0 1px var(--live-line);
  }
  .pill.wait {
    background: var(--wait-fill);
    color: var(--wait-text);
  }
  .pill.ok {
    background: var(--ok-fill);
    color: var(--ok-text);
  }
  .pill.merged {
    background: var(--merged-fill);
    color: var(--goal-text);
  }
  .pill.goal {
    background: var(--goal-fill);
    color: var(--goal-text);
  }
  .pill.fail {
    background: var(--fail-fill);
    color: var(--fail-text);
  }
  .counts {
    font-size: 11.5px;
    color: var(--muted);
    display: inline-flex;
    align-items: center;
    gap: 4px;
  }
  .c-open {
    color: var(--wait-text);
    font-weight: 500;
  }
  .c-ok {
    color: var(--ok-text);
  }
  .sep {
    color: var(--faint);
  }
  .time {
    font-size: 11.5px;
    color: var(--muted);
  }
  .btn,
  .icon-btn {
    border: 0;
    background: var(--surface);
    color: var(--ink-2);
    box-shadow: 0 0 0 1px var(--line);
    border-radius: 6px;
    padding: 3px 8px;
    font: inherit;
    font-size: 11.5px;
    line-height: 1.35;
    cursor: pointer;
    text-decoration: none;
    white-space: nowrap;
  }
  .btn:hover,
  .icon-btn:hover {
    background: var(--ctl-hover);
    color: var(--ink);
  }
  .btn.link {
    color: var(--link);
  }
  .icon-btn {
    padding: 3px 7px;
  }
  .activity {
    font-size: 12.5px;
    color: var(--ink-2);
  }
  .summary {
    font-size: 13px;
    line-height: 1.5;
    color: var(--ink);
    background: var(--surface);
    border-radius: 8px;
    padding: 8px 10px;
    box-shadow: 0 0 0 1px var(--line);
  }
  .notice {
    font-size: 12.5px;
    color: var(--fail-text);
    background: var(--fail-soft);
    border-radius: 8px;
    padding: 7px 10px;
    box-shadow: 0 0 0 1px var(--fail-line);
  }
  .threads {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .resolved-group {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .resolved-toggle {
    align-self: flex-start;
    display: inline-flex;
    align-items: center;
    gap: 5px;
    border: 0;
    background: transparent;
    color: var(--muted);
    font: inherit;
    font-size: 12px;
    padding: 2px 4px;
    border-radius: 6px;
    cursor: pointer;
  }
  .resolved-toggle:hover {
    color: var(--ink);
    background: var(--soft-hover);
  }
  .general {
    display: flex;
    flex-direction: column;
    gap: 6px;
    padding: 8px 10px;
    background: var(--surface);
    border-radius: 8px;
    box-shadow: 0 0 0 1px var(--line);
  }
  .general-title {
    font-size: 11.5px;
    font-weight: 600;
    color: var(--muted);
    text-transform: uppercase;
    letter-spacing: 0.03em;
  }
  .general-item {
    font-size: 12.5px;
    color: var(--ink);
  }
  .file-ref {
    display: inline-block;
    margin-bottom: 3px;
    font: 600 11.5px/1.3 "JetBrains Mono", var(--mono);
    color: var(--ink-2);
    background: var(--surface-2);
    padding: 1px 5px;
    border-radius: 4px;
  }
  .state,
  .empty {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 12.5px;
    color: var(--muted);
    padding: 4px 2px;
  }
  .state.error {
    color: var(--fail-text);
    justify-content: space-between;
  }
  :global([data-phone]) .btn,
  :global([data-phone]) .icon-btn {
    min-height: var(--tap);
    display: inline-flex;
    align-items: center;
  }
</style>
