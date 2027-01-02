// Pure interleaving of code-review rounds and plan-review blocks into chat feed rows,
// plus helper functions for fetching `get_task_review` via `POST /api/action`.
import type { Panel } from "../../../lib/panel.svelte.ts";
import type { Task } from "../../../lib/types.ts";
import type { Row } from "./feed.ts";
import type { PlanReviewData, ReviewRoundData, TaskReviewResponse } from "./reviewTypes.ts";

export interface MergeReviewOptions {
  role: string;
  showPlanReview?: boolean;
  showCodeReview?: boolean;
}

/** Whether a chat tab with `role` for `task` should display plan-review and/or code-review blocks. */
export function shouldShowReview(role: string, task: Task | undefined): { showPlanReview: boolean; showCodeReview: boolean } {
  if (!task || role === "reviewer" || role === "coordinator" || role === "designer") {
    return { showPlanReview: false, showCodeReview: false };
  }
  const items = task.session_steps?.items ?? [];
  const hasWorker = items.some((i) => i.role === "worker");
  const hasPlanner = items.some((i) => i.role === "planner");
  if (role === "planner") {
    // Self-executed tasks have no separate worker session: show both plan review and code review rounds in the planner chat.
    return { showPlanReview: true, showCodeReview: !hasWorker && (task.pr !== null || task.rounds > 0) };
  }
  // Worker (or default task session): always show code review; also show plan review if there is no separate planner session.
  return { showPlanReview: !hasPlanner, showCodeReview: true };
}

/** Whether it makes sense to fetch `get_task_review` for `task` right now. */
export function hasReviewContext(task: Task | undefined): boolean {
  if (!task) return false;
  if (task.pr !== null || task.rounds > 0) return true;
  if ((task.session_steps?.rounds?.length ?? 0) > 0) return true;
  return task.state === "plan_check" || task.state === "plan_review" || task.state === "in_review" || task.state === "merged";
}

/** Stable signature of task review-relevant state; when it changes, cached review data is reloaded. */
export function reviewSignature(task: Task | undefined): string {
  if (!task) return "";
  const rounds = (task.session_steps?.rounds ?? [])
    .map((r) => `${r.n}:${r.review?.state ?? ""}:${r.fix?.state ?? ""}:${r.approved ? 1 : 0}`)
    .join(",");
  return [
    task.state,
    task.pr ?? "",
    task.pr_state ?? "",
    task.rounds,
    task.activity ?? "",
    task.updated_at,
    rounds,
  ].join("|");
}

function parseAt(value: string | null | undefined): number | null {
  if (!value) return null;
  const ms = Date.parse(value);
  return Number.isFinite(ms) ? ms : null;
}

/**
 * Finds the index in `rows` where a block timestamped `targetMs` should be inserted:
 * after the last row with `at <= targetMs`, advancing past any folded/versioned child rows
 * so review blocks are never trapped inside a collapsed fold.
 */
function insertionIndex(rows: Row[], targetMs: number | null): number {
  if (rows.length === 0 || targetMs === null) return rows.length;
  let lastIdx = -1;
  let hasAnyTimestamp = false;
  for (let i = 0; i < rows.length; i++) {
    const rowMs = parseAt(rows[i]!.at);
    if (rowMs !== null) {
      hasAnyTimestamp = true;
      if (rowMs <= targetMs) {
        lastIdx = i;
      }
    }
  }
  if (lastIdx < 0) return hasAnyTimestamp ? 0 : rows.length;
  let idx = lastIdx + 1;
  // Never split a folded or versioned stretch.
  while (idx < rows.length && (rows[idx]!.fold !== undefined || rows[idx]!.version !== undefined)) {
    idx++;
  }
  return idx;
}

interface PendingBlock {
  row: Row;
  atMs: number | null;
  order: number;
  pinToEnd: boolean;
}

/**
 * Interleaves `PlanReviewBlock` and `ReviewRoundBlock` rows into `rows` chronologically while preserving
 * the relative order of all chat rows. Active live blocks (`active_round`, running `plan_review`) are pinned at the end.
 */
export function mergeReviewRows(rows: Row[], review: TaskReviewResponse | null, opts: MergeReviewOptions): Row[] {
  if (!review) return rows;
  const showPlan = opts.showPlanReview ?? opts.role === "planner";
  const showCode = opts.showCodeReview ?? opts.role === "worker";
  if (!showPlan && !showCode) return rows;

  const blocks: PendingBlock[] = [];
  let order = 0;

  if (showPlan && review.plan_review) {
    const pr: PlanReviewData = review.plan_review;
    blocks.push({
      row: { key: `plan-review:${pr.status}:${pr.at || "live"}`, kind: "plan_review", planReview: pr, at: pr.at },
      atMs: parseAt(pr.at),
      order: order++,
      pinToEnd: pr.status === "running",
    });
  }

  if (showCode) {
    const rounds = Array.isArray(review.rounds) ? review.rounds : [];
    for (const round of rounds) {
      blocks.push({
        row: { key: `review-round:${round.round}:${round.status}`, kind: "review_round", round, at: round.at },
        atMs: parseAt(round.at),
        order: order++,
        pinToEnd: false,
      });
    }
    if (review.active_round) {
      const active: ReviewRoundData = review.active_round;
      blocks.push({
        row: { key: `review-active:${active.round}:${active.status}`, kind: "review_round", round: active, at: active.at },
        atMs: null,
        order: order++,
        pinToEnd: true,
      });
    }
  }

  if (blocks.length === 0) return rows;

  // Insert each non-pinned block at its chronological position against the original chat rows.
  const buckets = new Map<number, PendingBlock[]>();
  const tail: PendingBlock[] = [];
  for (const block of blocks) {
    if (block.pinToEnd) {
      tail.push(block);
      continue;
    }
    const idx = insertionIndex(rows, block.atMs);
    const list = buckets.get(idx);
    if (list) list.push(block);
    else buckets.set(idx, [block]);
  }

  const sortBucket = (list: PendingBlock[]) =>
    list.sort((a, b) => {
      if (a.atMs !== null && b.atMs !== null && a.atMs !== b.atMs) return a.atMs - b.atMs;
      return a.order - b.order;
    });

  const out: Row[] = [];
  for (let i = 0; i <= rows.length; i++) {
    const list = buckets.get(i);
    if (list) {
      sortBucket(list);
      for (const b of list) out.push(b.row);
    }
    if (i < rows.length) out.push(rows[i]!);
  }
  for (const b of tail) out.push(b.row);
  return out;
}

/** Fetches normalized review data for a task via `POST /api/action` (`get_task_review`). */
export async function fetchTaskReview(
  panel: Panel,
  project: string,
  taskId: string,
  refresh = false,
): Promise<TaskReviewResponse> {
  const request: Record<string, unknown> = {
    action: "get_task_review",
    project,
    id: taskId,
  };
  if (refresh) {
    request.value = { refresh: true };
  }
  const raw = await panel.api.action<Partial<TaskReviewResponse>>(request as never);
  return {
    pr: raw?.pr ?? null,
    pr_url: raw?.pr_url ?? null,
    pr_state: raw?.pr_state ?? null,
    fetched_at: raw?.fetched_at ?? null,
    active_round: raw?.active_round ?? null,
    rounds: Array.isArray(raw?.rounds) ? raw.rounds : [],
    plan_review: raw?.plan_review ?? null,
    ...(raw?.refresh_error ? { refresh_error: raw.refresh_error } : {}),
  };
}
