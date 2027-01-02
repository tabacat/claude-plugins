export type ReviewCommentRole = "reviewer" | "worker" | "human";

export type ReviewSeverity = "blocking" | "question" | "nit";

export interface ReviewThreadComment {
  id: number;
  author: string;
  avatar_url?: string | null;
  role: ReviewCommentRole;
  body: string;
  created_at: string;
  html_url?: string | null;
}

export interface ReviewThreadData {
  id: string;
  comment_id: number;
  path: string;
  line: number | null;
  start_line?: number | null;
  side?: "LEFT" | "RIGHT" | null;
  diff_hunk?: string | null;
  is_resolved: boolean;
  is_outdated?: boolean;
  severity?: ReviewSeverity | null;
  round?: number | null;
  html_url?: string | null;
  comments: ReviewThreadComment[];
}

export type ReviewRoundStatus =
  | "running"
  | "waiting_ci"
  | "changes_requested"
  | "approved"
  | "merged"
  | "human_input"
  | "ci_failed"
  | "merge_conflict"
  | "limit_reached"
  | "paused"
  | "blocked"
  | "error";

export interface ReviewGeneralComment {
  severity?: ReviewSeverity | null;
  file?: string | null;
  line?: number | null;
  text: string;
  author?: string | null;
  html_url?: string | null;
}

export interface ReviewRoundData {
  round: number;
  max_rounds?: number | null;
  status: ReviewRoundStatus;
  at: string;
  activity?: string | null;
  summary?: string | null;
  message?: string | null;
  pr?: number | null;
  pr_url?: string | null;
  reviewer_sid?: string | null;
  threads: ReviewThreadData[];
  general_comments?: ReviewGeneralComment[];
}

export type PlanReviewStatus = "running" | "ok" | "findings" | "error";

export interface PlanReviewFinding {
  severity: ReviewSeverity;
  section: string;
  text: string;
}

export interface PlanReviewData {
  status: PlanReviewStatus;
  at: string;
  pr?: number | null;
  pr_url?: string | null;
  summary?: string | null;
  message?: string | null;
  findings: PlanReviewFinding[];
  reviewer_sid?: string | null;
}

export interface TaskReviewResponse {
  pr: number | null;
  pr_url: string | null;
  pr_state: string | null;
  fetched_at: string | null;
  active_round: ReviewRoundData | null;
  rounds: ReviewRoundData[];
  plan_review: PlanReviewData | null;
  refresh_error?: string | null;
}
