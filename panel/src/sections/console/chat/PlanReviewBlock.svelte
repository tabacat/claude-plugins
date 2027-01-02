<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import Markdown from "./Markdown.svelte";
  import type { PlanReviewData, PlanReviewStatus, ReviewSeverity } from "./reviewTypes.ts";

  let {
    planReview,
    loading = false,
    error = null,
    onlink = () => {},
    onrefresh,
    onopensession,
  }: {
    planReview: PlanReviewData | null;
    loading?: boolean;
    error?: string | null;
    onlink?: (href: string, outside: boolean) => void;
    onrefresh?: () => void;
    onopensession?: (sid: string) => void;
  } = $props();

  const isLive = $derived(planReview?.status === "running");
  const info = $derived(planReview ? statusInfo(planReview.status) : null);

  function statusInfo(status: PlanReviewStatus): { label: string; tone: string } {
    switch (status) {
      case "running":
        return { label: T("Проверяет план…", "Checking plan…"), tone: "run" };
      case "ok":
        return { label: T("План без замечаний", "Plan OK"), tone: "ok" };
      case "findings":
        return { label: T("Есть замечания", "Findings"), tone: "wait" };
      case "error":
        return { label: T("Ошибка проверки", "Check failed"), tone: "fail" };
    }
  }

  function severityLabel(sev: ReviewSeverity): string {
    if (sev === "blocking") return T("блокер", "blocking");
    if (sev === "question") return T("вопрос", "question");
    return T("мелочь", "nit");
  }
</script>

<section class={["plan-review", { live: isLive }]}>
  {#if loading}
    <div class="state">
      <span class="pulse" aria-hidden="true"></span>
      <span>{T("Загружаем проверку плана…", "Loading plan check…")}</span>
    </div>
  {:else if error}
    <div class="state error">
      <span>{error}</span>
      {#if onrefresh}
        <button type="button" class="btn" onclick={onrefresh}>{T("Повторить", "Retry")}</button>
      {/if}
    </div>
  {:else if planReview && info}
    <header class="bar">
      <div class="left">
        <span class={["dot", info.tone, { pulse: isLive }]} aria-hidden="true"></span>
        <span class="title">{T("Проверка плана", "Plan check")}</span>
        <span class={["pill", info.tone]}>{info.label}</span>
      </div>
      <div class="right">
        {#if planReview.reviewer_sid && onopensession}
          <button type="button" class="btn" onclick={() => onopensession(planReview.reviewer_sid!)}>
            {T("Сессия ревьюера", "Reviewer session")}
          </button>
        {/if}
        {#if planReview.pr && planReview.pr_url}
          <a
            class="btn link"
            href={planReview.pr_url}
            rel="noopener noreferrer"
            onclick={(event) => {
              event.preventDefault();
              onlink(planReview.pr_url!, event.ctrlKey || event.metaKey);
            }}
          >PR #{planReview.pr} ↗</a>
        {/if}
      </div>
    </header>

    {#if planReview.summary}
      <div class="summary"><Markdown text={planReview.summary} {onlink} /></div>
    {/if}

    {#if planReview.message}
      <div class="notice">{planReview.message}</div>
    {/if}

    {#if planReview.findings.length > 0}
      <ul class="findings">
        {#each planReview.findings as item, i (i)}
          <li class="finding">
            <div class="finding-head">
              <span class={["sev", item.severity]}>{severityLabel(item.severity)}</span>
              {#if item.section}
                <span class="section">{item.section}</span>
              {/if}
            </div>
            <div class="finding-body"><Markdown text={item.text} {onlink} /></div>
          </li>
        {/each}
      </ul>
    {:else if planReview.status === "ok" && !planReview.summary}
      <div class="state">{T("Замечаний к плану нет.", "No findings on the plan.")}</div>
    {/if}
  {:else}
    <div class="state">{T("Проверка плана ещё не запускалась.", "Plan check has not run yet.")}</div>
  {/if}
</section>

<style>
  .plan-review {
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 10px 12px;
    border-radius: 12px;
    background: var(--surface-2);
    box-shadow: 0 0 0 1px var(--line);
  }
  .plan-review.live {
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
  .left,
  .right {
    display: flex;
    align-items: center;
    gap: 6px;
    flex-wrap: wrap;
  }
  .dot {
    width: 8px;
    height: 8px;
    border-radius: 50%;
    background: var(--role-reviewer);
  }
  .dot.run {
    background: var(--run);
  }
  .dot.ok {
    background: var(--w-done);
  }
  .dot.wait {
    background: var(--w-wait);
  }
  .dot.fail {
    background: var(--w-fail);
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
  .pill {
    font-size: 11px;
    font-weight: 600;
    padding: 2px 8px;
    border-radius: 999px;
  }
  .pill.run {
    background: var(--live-bg);
    color: var(--run);
    box-shadow: 0 0 0 1px var(--live-line);
  }
  .pill.ok {
    background: var(--ok-fill);
    color: var(--ok-text);
  }
  .pill.wait {
    background: var(--wait-fill);
    color: var(--wait-text);
  }
  .pill.fail {
    background: var(--fail-fill);
    color: var(--fail-text);
  }
  .btn {
    border: 0;
    background: var(--surface);
    color: var(--ink-2);
    box-shadow: 0 0 0 1px var(--line);
    border-radius: 6px;
    padding: 3px 8px;
    font: inherit;
    font-size: 11.5px;
    cursor: pointer;
    text-decoration: none;
  }
  .btn:hover {
    background: var(--ctl-hover);
    color: var(--ink);
  }
  .btn.link {
    color: var(--link);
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
  .findings {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .finding {
    background: var(--surface);
    border-radius: 8px;
    padding: 8px 10px;
    box-shadow: 0 0 0 1px var(--line);
  }
  .finding-head {
    display: flex;
    align-items: center;
    gap: 6px;
    margin-bottom: 4px;
  }
  .sev {
    font-size: 11px;
    font-weight: 600;
    border-radius: 999px;
    padding: 1px 7px;
  }
  .sev.blocking {
    background: var(--fail-fill);
    color: var(--fail-text);
  }
  .sev.question {
    background: var(--goal-fill);
    color: var(--goal-text);
  }
  .sev.nit {
    background: var(--wait-fill);
    color: var(--wait-text);
  }
  .section {
    font: 600 11.5px/1.3 "JetBrains Mono", var(--mono);
    color: var(--muted);
  }
  .finding-body {
    font-size: 12.5px;
    line-height: 1.5;
    color: var(--ink);
  }
  .state {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 12.5px;
    color: var(--muted);
  }
  .state.error {
    color: var(--fail-text);
  }
</style>
