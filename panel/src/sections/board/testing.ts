// Small tasks, projects and states for the tests of this section: each names only what the test is about.
import type { PanelState, Project, Task } from "../../lib/types.ts";

const AT = "2026-01-01T00:00:00Z";

export function makeTask(id: string, fields: Partial<Task> = {}): Task {
  return {
    id, title: `Title of ${id}`, state: "in_progress", label: "label", kind: "task", answer: null, stage: 3, skipped: [], complexity: null, pr: null, pr_state: null, pr_url: null,
    rounds: 0, max_rounds: 5, allowed_paths: [], tokens: 0, cycles: {}, steps: [], usage: {}, cost: 0, session: null, sessions: [], session_steps: { items: [], rounds: [] },
    session_now: null, pending: [], needs: null, action: null, hold: null, activity: null, waits_for: [], serve: [], ci: null, ci_checks: null, step_scripts: [], scripts_pending: false,
    models: {}, reviewer_session: null, depends_on: [], state_at: AT, split_of: null, split_into: [], goal: null, goal_round: null, goal_info: null, created_at: AT, updated_at: AT,
    active_at: AT, open_url: null, launching: false, review_lock: false, amendments: 0, amend_pending: 0, wants_paths: [], questions: [], asks_paths: false,
    ...fields,
  };
}

let made = 0;

export const makeProject = (fields: Partial<Project> = {}): Project => ({ key: `p${++made}`, name: "webshop", base: "main", tasks: [], ...fields });

export const makeState = (projects: Project[]): PanelState => ({ version: "1", lang: "en", service: true, now: AT, projects });
