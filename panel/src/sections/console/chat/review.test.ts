import { describe, expect, it } from "vitest";
import type { Task } from "../../../lib/types.ts";
import type { Row } from "./feed.ts";
import { hasReviewContext, mergeReviewRows, reviewSignature, shouldShowReview } from "./review.ts";
import type { PlanReviewData, ReviewRoundData, TaskReviewResponse } from "./reviewTypes.ts";

const makeRound = (round: number, at: string, status: ReviewRoundData["status"] = "changes_requested"): ReviewRoundData => ({
  round,
  max_rounds: 3,
  status,
  at,
  summary: `Round ${round}`,
  threads: [],
});

const makePlanReview = (at: string, status: PlanReviewData["status"] = "findings"): PlanReviewData => ({
  status,
  at,
  summary: "Plan checked",
  findings: [],
});

const emptyReview = (patch: Partial<TaskReviewResponse> = {}): TaskReviewResponse => ({
  pr: 42,
  pr_url: "https://github.com/acme/repo/pull/42",
  pr_state: "open",
  fetched_at: "2026-01-01T12:00:00Z",
  active_round: null,
  rounds: [],
  plan_review: null,
  ...patch,
});

describe("mergeReviewRows", () => {
  it("interleaves code review rounds chronologically between worker turns and pins active_round at end", () => {
    const rows: Row[] = [
      { key: "u1", kind: "user", text: "Start", own: false, turn: 1, at: "2026-01-01T10:00:00Z" },
      { key: "t1", kind: "text", text: "Done part 1", at: "2026-01-01T10:10:00Z" },
      { key: "u2", kind: "user", text: "Fix review", own: false, turn: 2, at: "2026-01-01T10:20:00Z" },
      { key: "t2", kind: "text", text: "Fixed", at: "2026-01-01T10:30:00Z" },
    ];
    const review = emptyReview({
      rounds: [makeRound(1, "2026-01-01T10:15:00Z", "changes_requested")],
      active_round: makeRound(2, "2026-01-01T10:35:00Z", "running"),
    });

    const merged = mergeReviewRows(rows, review, { role: "worker" });

    expect(merged.map((r) => r.key)).toEqual([
      "u1",
      "t1",
      "review-round:1:changes_requested",
      "u2",
      "t2",
      "review-active:2:running",
    ]);
  });

  it("never inserts a review round inside a folded stretch", () => {
    const rows: Row[] = [
      { key: "f1", kind: "fold", ms: 1000, at: "2026-01-01T10:00:00Z" },
      { key: "tool1", kind: "tools", tools: [], live: null, fold: "f1", at: "2026-01-01T10:01:00Z" },
      { key: "tool2", kind: "tools", tools: [], live: null, fold: "f1", at: "2026-01-01T10:05:00Z" },
      { key: "t1", kind: "text", text: "Final answer", at: "2026-01-01T10:06:00Z" },
    ];
    const review = emptyReview({
      rounds: [makeRound(1, "2026-01-01T10:02:00Z", "changes_requested")],
    });

    const merged = mergeReviewRows(rows, review, { role: "worker" });

    expect(merged.map((r) => r.key)).toEqual([
      "f1",
      "tool1",
      "tool2",
      "review-round:1:changes_requested",
      "t1",
    ]);
  });

  it("renders plan_review in planner chat and pins running plan_review to the end", () => {
    const rows: Row[] = [
      { key: "t1", kind: "text", text: "Drafted plan", at: "2026-01-01T09:00:00Z" },
      { key: "t2", kind: "text", text: "Updated plan", at: "2026-01-01T09:20:00Z" },
    ];

    const completed = mergeReviewRows(
      rows,
      emptyReview({ plan_review: makePlanReview("2026-01-01T09:10:00Z", "findings") }),
      { role: "planner", showPlanReview: true, showCodeReview: false },
    );
    expect(completed.map((r) => r.key)).toEqual(["t1", "plan-review:findings:2026-01-01T09:10:00Z", "t2"]);

    const running = mergeReviewRows(
      rows,
      emptyReview({ plan_review: makePlanReview("2026-01-01T09:05:00Z", "running") }),
      { role: "planner", showPlanReview: true, showCodeReview: false },
    );
    expect(running.map((r) => r.key)).toEqual(["t1", "t2", "plan-review:running:2026-01-01T09:05:00Z"]);
  });

  it("supports self-executed tasks showing both plan_review and code review rounds", () => {
    const rows: Row[] = [
      { key: "t1", kind: "text", text: "Plan", at: "2026-01-01T09:00:00Z" },
      { key: "t2", kind: "text", text: "Implementation", at: "2026-01-01T10:00:00Z" },
    ];
    const review = emptyReview({
      plan_review: makePlanReview("2026-01-01T09:15:00Z", "ok"),
      rounds: [makeRound(1, "2026-01-01T10:15:00Z", "merged")],
    });

    const merged = mergeReviewRows(rows, review, { role: "planner", showPlanReview: true, showCodeReview: true });
    expect(merged.map((r) => r.key)).toEqual([
      "t1",
      "plan-review:ok:2026-01-01T09:15:00Z",
      "t2",
      "review-round:1:merged",
    ]);
  });

  it("falls back to end of feed when timestamps are missing", () => {
    const rows: Row[] = [{ key: "t1", kind: "text", text: "Hello" }];
    const review = emptyReview({ rounds: [makeRound(1, "", "approved")] });

    const merged = mergeReviewRows(rows, review, { role: "worker" });
    expect(merged.map((r) => r.key)).toEqual(["t1", "review-round:1:approved"]);
  });

  it("places a review block at the top when it precedes all visible timestamped rows", () => {
    const rows: Row[] = [
      { key: "t1", kind: "text", text: "Later message", at: "2026-01-01T11:00:00Z" },
      { key: "t2", kind: "text", text: "Even later", at: "2026-01-01T12:00:00Z" },
    ];
    const review = emptyReview({ rounds: [makeRound(1, "2026-01-01T10:00:00Z", "changes_requested")] });

    const merged = mergeReviewRows(rows, review, { role: "worker" });
    expect(merged.map((r) => r.key)).toEqual(["review-round:1:changes_requested", "t1", "t2"]);
  });

  it("handles missing or non-array rounds safely (e.g. generic { ok: true } responses)", () => {
    const rows: Row[] = [{ key: "t1", kind: "text", text: "Hello" }];
    const merged = mergeReviewRows(rows, { ok: true } as unknown as TaskReviewResponse, { role: "worker" });
    expect(merged).toEqual(rows);
  });
});

describe("shouldShowReview and reviewSignature", () => {
  const baseTask = (patch: Partial<Task> = {}): Task =>
    ({
      id: "t1",
      title: "Test",
      state: "in_review",
      pr: 10,
      pr_state: "open",
      rounds: 1,
      activity: "Reviewing",
      updated_at: "2026-01-01T10:00:00Z",
      session_steps: {
        items: [{ key: "p1", role: "planner", sid: "s1", state: "done" }],
        rounds: [{ n: 1, review: { key: "r1", state: "done" }, fix: null, approved: false }],
      },
      ...patch,
    }) as Task;

  it("enables both plan and code review for self-executed planner sessions without a worker", () => {
    const flags = shouldShowReview("planner", baseTask());
    expect(flags).toEqual({ showPlanReview: true, showCodeReview: true });
    expect(shouldShowReview("reviewer", baseTask())).toEqual({ showPlanReview: false, showCodeReview: false });
    expect(hasReviewContext(baseTask())).toBe(true);
  });

  it("changes reviewSignature when rounds, state, or activity change", () => {
    const s1 = reviewSignature(baseTask());
    const s2 = reviewSignature(baseTask({ rounds: 2 }));
    const s3 = reviewSignature(baseTask({ activity: "Waiting CI" }));
    expect(s1).not.toBe(s2);
    expect(s1).not.toBe(s3);
  });
});
