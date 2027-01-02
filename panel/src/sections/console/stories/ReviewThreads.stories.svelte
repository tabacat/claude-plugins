<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import ReviewRoundBlock from "../chat/ReviewRoundBlock.svelte";
  import PlanReviewBlock from "../chat/PlanReviewBlock.svelte";
  import type { PlanReviewData, ReviewRoundData, ReviewThreadData } from "../chat/reviewTypes.ts";

  const THREAD_OPEN: ReviewThreadData = {
    id: "PRRT_kwDOOpen1",
    comment_id: 101,
    path: "dotnet/src/Aiflow.Queue/Review/ReviewSnapshot.cs",
    line: 84,
    start_line: 79,
    side: "RIGHT",
    severity: "blocking",
    is_resolved: false,
    html_url: "https://github.com/example/repo/pull/42#discussion_r101",
    diff_hunk: [
      "@@ -76,10 +76,12 @@ public static class ReviewSnapshot",
      "     var existing = store.ReviewSnapshot(tid);",
      "     var rounds = existing?[\"rounds\"]?.AsArray() ?? new JsonArray();",
      "-    rounds.Add(roundEntry);",
      "+    var index = FindRound(rounds, roundNumber);",
      "+    if (index >= 0) rounds[index] = roundEntry;",
      "+    else rounds.Add(roundEntry);",
      "     snapshot[\"rounds\"] = rounds;",
    ].join("\n"),
    comments: [
      {
        id: 101,
        author: "takt-reviewer",
        role: "reviewer",
        created_at: "2027-01-02T14:12:00Z",
        body: "When `existing` is mutated in place, `existing[\"rounds\"]` already has a parent `JsonObject`. Assigning `snapshot[\"rounds\"] = rounds` will throw `InvalidOperationException: The node already has a parent` if `snapshot` is a new object.",
      },
      {
        id: 102,
        author: "takt-worker",
        role: "worker",
        created_at: "2027-01-02T14:16:00Z",
        body: "Good catch — I'll clone `existing` via `.DeepClone().AsObject()` before updating `rounds` and add a unit test covering consecutive rounds.",
      },
    ],
  };

  const THREAD_HUMAN: ReviewThreadData = {
    id: "PRRT_kwDOHuman2",
    comment_id: 205,
    path: "panel/src/sections/console/chat/ReviewRoundBlock.svelte",
    line: 42,
    side: "RIGHT",
    is_resolved: false,
    html_url: "https://github.com/example/repo/pull/42#discussion_r205",
    diff_hunk: [
      "@@ -38,6 +38,7 @@",
      "   const openThreads = $derived(round ? round.threads.filter((t) => !t.is_resolved) : []);",
      "+  const resolvedThreads = $derived(round ? round.threads.filter((t) => t.is_resolved) : []);",
    ].join("\n"),
    comments: [
      {
        id: 205,
        author: "alice",
        role: "human",
        created_at: "2027-01-02T14:18:00Z",
        body: "Can we keep resolved threads collapsed by default so long PRs don't flood the chat?",
      },
    ],
  };

  const THREAD_RESOLVED: ReviewThreadData = {
    id: "PRRT_kwDOResolved3",
    comment_id: 103,
    path: "panel/src/sections/console/chat/review.ts",
    line: 19,
    side: "RIGHT",
    severity: "nit",
    is_resolved: true,
    html_url: "https://github.com/example/repo/pull/42#discussion_r103",
    diff_hunk: [
      "@@ -16,4 +16,5 @@ export function mergeReviewRows(",
      "   const out: Row[] = [];",
      "+  let idx = 0;",
    ].join("\n"),
    comments: [
      {
        id: 103,
        author: "takt-reviewer",
        role: "reviewer",
        created_at: "2027-01-02T14:12:00Z",
        body: "Prefer a descriptive name like `roundIndex` instead of `idx`.",
      },
      {
        id: 104,
        author: "takt-worker",
        role: "worker",
        created_at: "2027-01-02T14:15:00Z",
        body: "Renamed to `roundIndex`.",
      },
      {
        id: 105,
        author: "takt-reviewer",
        role: "reviewer",
        created_at: "2027-01-02T14:21:00Z",
        body: "Accepted: renamed in the latest commit.",
      },
    ],
  };

  const ROUND_CHANGES: ReviewRoundData = {
    round: 1,
    max_rounds: 3,
    status: "changes_requested",
    at: "2027-01-02T14:12:00Z",
    pr: 42,
    pr_url: "https://github.com/example/repo/pull/42",
    reviewer_sid: "rev-001",
    summary: "Found one blocking `JsonNode` parent-ownership bug in `ReviewSnapshot.cs` and one minor naming nit.",
    threads: [THREAD_OPEN, THREAD_HUMAN, THREAD_RESOLVED],
  };

  const ROUND_LIVE: ReviewRoundData = {
    round: 2,
    max_rounds: 3,
    status: "running",
    at: "2027-01-02T14:22:00Z",
    pr: 42,
    pr_url: "https://github.com/example/repo/pull/42",
    reviewer_sid: "rev-002",
    activity: "Ревьюер проверяет правки после раунда 1…",
    threads: [THREAD_RESOLVED],
  };

  const ROUND_APPROVED: ReviewRoundData = {
    round: 2,
    max_rounds: 3,
    status: "merged",
    at: "2027-01-02T14:26:00Z",
    pr: 42,
    pr_url: "https://github.com/example/repo/pull/42",
    reviewer_sid: "rev-002",
    summary: "All blocking issues addressed and tests pass. Approved and merged.",
    threads: [
      { ...THREAD_OPEN, is_resolved: true },
      THREAD_RESOLVED,
    ],
  };

  const PLAN_FINDINGS: PlanReviewData = {
    status: "findings",
    at: "2027-01-02T13:40:00Z",
    pr: 42,
    pr_url: "https://github.com/example/repo/pull/42",
    reviewer_sid: "plan-rev-001",
    summary: "Plan is clear overall; one contract detail needs clarification before implementation.",
    findings: [
      {
        severity: "blocking",
        section: "Interfaces and data",
        text: "Specify whether `get_task_review` is allowed in hub/server mode (`RemoteOk = true`) and how it behaves when the node is offline.",
      },
      {
        severity: "nit",
        section: "Tests",
        text: "Include a test for stripping `<!-- ai-review-reply -->` markers from thread bodies.",
      },
    ],
  };

  const { Story } = defineMeta({
    title: "Console/Review threads",
    component: ReviewRoundBlock,
    parameters: { layout: "fullscreen" },
  });
</script>

<Story name="In chat feed (changes requested)">
  {#snippet template()}
    <div class="column">
      <div class="chat-msg">
        <div class="who"><span class="av worker">W</span><b>Worker</b></div>
        <p>Implemented `ReviewSnapshot` caching and wired `get_task_review`. Opened PR #42 and sent it to review.</p>
      </div>
      <ReviewRoundBlock round={ROUND_CHANGES} onrefresh={() => {}} onopensession={() => {}} />
      <div class="chat-msg">
        <div class="who"><span class="av worker">W</span><b>Worker</b></div>
        <p>Fixed the `JsonNode` cloning bug, replied to the threads, and pushed the update for round 2.</p>
      </div>
      <ReviewRoundBlock round={ROUND_LIVE} onrefresh={() => {}} onopensession={() => {}} />
    </div>
  {/snippet}
</Story>

<Story name="Live in progress">
  {#snippet template()}
    <div class="column">
      <ReviewRoundBlock round={ROUND_LIVE} onrefresh={() => {}} onopensession={() => {}} />
    </div>
  {/snippet}
</Story>

<Story name="Approved and merged">
  {#snippet template()}
    <div class="column">
      <ReviewRoundBlock round={ROUND_APPROVED} onrefresh={() => {}} onopensession={() => {}} />
    </div>
  {/snippet}
</Story>

<Story name="Plan check">
  {#snippet template()}
    <div class="column">
      <div class="chat-msg">
        <div class="who"><span class="av planner">P</span><b>Planner</b></div>
        <p>Published the implementation plan in draft PR #42. Waiting for plan check.</p>
      </div>
      <PlanReviewBlock planReview={PLAN_FINDINGS} onopensession={() => {}} />
      <PlanReviewBlock planReview={{ status: "running", at: "2027-01-02T13:45:00Z", findings: [] }} />
      <PlanReviewBlock planReview={{ status: "ok", at: "2027-01-02T13:47:00Z", pr: 42, pr_url: "https://github.com/example/repo/pull/42", summary: "All findings addressed.", findings: [] }} />
    </div>
  {/snippet}
</Story>

<Story name="Loading, empty and error">
  {#snippet template()}
    <div class="column">
      <ReviewRoundBlock round={null} loading={true} />
      <ReviewRoundBlock round={null} />
      <ReviewRoundBlock round={null} error="Не удалось загрузить треды с GitHub: gh api returned 502" onrefresh={() => {}} />
    </div>
  {/snippet}
</Story>

<style>
  .column {
    display: flex;
    flex-direction: column;
    gap: 12px;
    box-sizing: border-box;
    width: 780px;
    max-width: 100%;
    min-height: 320px;
    padding: 16px 18px;
    background: var(--surface);
    box-shadow: 0 0 0 1px var(--line);
    font-size: 13.5px;
    line-height: 1.55;
  }
  .chat-msg p {
    margin: 4px 0 0 26px;
    color: var(--ink);
  }
  .who {
    display: flex;
    align-items: center;
    gap: 6px;
    font-size: 12.5px;
    color: var(--ink);
  }
  .av {
    width: 20px;
    height: 20px;
    border-radius: 50%;
    display: inline-flex;
    align-items: center;
    justify-content: center;
    font-size: 11px;
    font-weight: 700;
    color: var(--surface);
  }
  .av.worker {
    background: var(--role-worker);
  }
  .av.planner {
    background: var(--role-planner);
  }
</style>
