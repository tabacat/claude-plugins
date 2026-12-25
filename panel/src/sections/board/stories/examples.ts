// Tasks and projects for the stories: each kind of brick, chip and header one time.
import { T } from "../../../lib/lang.svelte.ts";
import type { CiJob, GoalInfo, Project, StepScripts, Task } from "../../../lib/types.ts";
import { makeProject, makeTask } from "../testing.ts";

const PR = { pr: 12, pr_state: "open", pr_url: "https://github.com/acme/webshop/pull/12" } as const;
const minutesAgo = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();

const job = (name: string, status: string): CiJob => ({
  name, status, workflow: "CI", event: "push", note: null, run_id: 1, url: "https://github.com/acme/webshop/actions/runs/1",
  started_at: minutesAgo(9), completed_at: status === "in_progress" || status === "queued" ? null : minutesAgo(4),
});
const checks = (...jobs: CiJob[]): Task["ci_checks"] => ({ sha: "abc1234", started_at: minutesAgo(9), url: null, jobs });

const scripts = (...statuses: string[]): StepScripts[] => [{
  hook: "after_merge", step: 7, status: statuses.find((one) => one !== "ok") ?? "ok", busy: statuses.includes("run"),
  scripts: statuses.map((status, index) => ({
    cmd: ["npm run build", "npm run deploy", "npm run smoke"][index % 3]!, status, code: status === "fail" ? 1 : status === "ok" ? 0 : null,
    started: minutesAgo(6), at: status === "run" ? null : minutesAgo(3), log: true,
  })),
}];

/** Every kind of brick; the title says which one it is. */
export function brickTasks(): Task[] {
  const at = { state_at: minutesAgo(12), created_at: minutesAgo(300) };
  const session = { id: "s1", role: "worker", state: "working", waiting: false };
  return [
    makeTask("planning", { ...at, title: T("Идёт: план", "Running: the plan"), state: "planning", stage: 1, session: { ...session, role: "planner" } }),
    makeTask("designing", { ...at, title: T("Идёт: дизайн интерфейса", "Running: the interface design"), state: "designing", stage: 1, session: { ...session, role: "designer" } }),
    makeTask("design-waits", {
      ...at, title: T("Ждёт вас: посмотрите интерфейс", "Waits for you: look at the interface"), state: "designing", stage: 1, session: { ...session, role: "designer", state: "idle" },
      needs: T("дизайнер ждёт вас — посмотрите интерфейс и ответьте в его сессии", "the designer is waiting for you — look at the interface and answer in its session"),
    }),
    makeTask("working", { ...at, title: T("Идёт: код, с сессией", "Running: the code, with a session"), activity: T("пишет тесты корзины", "writes the tests of the cart"), session,
      session_steps: { items: [{ key: "s1", kind: "claude", sid: "s1", role: "worker", step: 3, round: null, half: null, label: "", started_at: at.state_at, state: "working", tool: "claude", model: "claude-sonnet-5-5", effort: "medium" }], rounds: [] } }),
    makeTask("reviewing", { ...at, title: T("Идёт: ревью с проверками", "Running: the review, with checks"), state: "in_review", stage: 5, rounds: 1, ...PR, ci_checks: checks(job("build", "success"), job("tests", "in_progress")) }),
    makeTask("approve", { ...at, title: T("Ждёт вас: план", "Waits for you: the plan"), state: "plan_review", stage: 2, needs: T("одобрите план", "approve the plan"), ...PR }),
    makeTask("question", { ...at, title: T("Ждёт вас: вопрос", "Waits for you: a question"), state: "plan_review", stage: 2, needs: T("ответьте на вопрос", "answer the question"), questions: [T("Хранить ли удалённые заказы?", "Keep the deleted orders?")], session: { ...session, role: "planner", state: "idle" } }),
    makeTask("stuck", { ...at, title: T("Застряла", "Stuck"), state: "needs_human", stage: 3, needs: T("нужен ключ платёжной системы", "the key of the payment provider is missing"), action: T("добавьте ключ и нажмите «Повторить»", "add the key and press “Retry”") }),
    makeTask("paths", { ...at, title: T("Застряла: защищённый путь", "Stuck: a protected path"), state: "needs_human", stage: 3, needs: T("защищённый путь .github/**", "protected path .github/**"), asks_paths: true, wants_paths: [".github/**"] }),
    makeTask("limit", { ...at, title: T("Ждёт разрешения по лимиту", "Waits for the permission at a limit"), limit_hold: { provider: "claude", role: "worker", at: minutesAgo(12) },
      activity: T("ждёт разрешения: лимит Claude", "waits for your permission: the limit of Claude") }),
    makeTask("paused", { ...at, title: T("На паузе", "Paused"), hold: { at: minutesAgo(12), reason: "manual" } }),
    makeTask("queued", { ...at, title: T("В очереди", "Queued"), state: "new", stage: 0 }),
    makeTask("blocked", { ...at, title: T("Ждёт другие задачи", "Waits for other tasks"), state: "new", stage: 0, depends_on: ["working", "stuck", "docs/other"], waits_for: ["working", "stuck", "docs/other"] }),
    makeTask("merged", { ...at, title: T("Смержена, скрипт упал", "Merged, a script failed"), state: "merged", stage: 7, ...PR, pr_state: "merged", step_scripts: scripts("ok", "fail") }),
    makeTask("done", { ...at, title: T("Выполнена без PR", "Done without a PR"), state: "done", stage: 7 }),
    makeTask("cancelled", { ...at, title: T("Снята", "Cancelled"), state: "cancelled" }),
    makeTask("unknown", { ...at, title: T("Состояние, которого панель не знает", "A state that the panel does not know"), state: "teleporting", label: "teleporting" }),
  ];
}

export const brickProject = (): Project[] => [makeProject({ key: "webshop", name: "webshop", monitor_pid: 1, tasks: brickTasks() })];

/** Tasks whose session a lost connection has stopped: the work itself, and one that the reviewer goes on with. */
export const lostProject = (): Project[] => {
  const session = { id: "s1", role: "worker", state: "blocked", waiting: false };
  const session_error = { text: "API Error: Connection refused (ECONNREFUSED)", at: minutesAgo(5) };
  return [makeProject({
    key: "webshop", name: "webshop", monitor_pid: 1,
    tasks: [
      makeTask("lost", { title: T("Связь пропала: код", "Lost connection: the code"), state_at: minutesAgo(12), session, session_error }),
      makeTask("lost-review", { title: T("Связь пропала: PR ждёт ревьюера", "Lost connection: the PR waits for the reviewer"), state: "ready", stage: 4, ...PR, session, session_error }),
    ],
  })];
};

/** A pull request with every state of its checks, and the scripts after a merge. */
export function checkTasks(): Task[] {
  const review = { state: "in_review", stage: 5, ...PR };
  return [
    makeTask("ci-ok", { ...review, title: T("Проверки прошли", "The checks passed"), ci_checks: checks(job("build", "success"), job("tests", "success"), job("deploy", "skipped")) }),
    makeTask("ci-fail", { ...review, title: T("Проверка упала", "A check failed"), ci_checks: checks(job("build", "success"), job("tests", "failure"), job("lint", "cancelled")) }),
    makeTask("ci-run", { ...review, title: T("Проверки идут", "The checks run"), ci_checks: checks(job("build", "success"), job("tests", "in_progress"), job("lint", "queued")) }),
    makeTask("ci-none", { ...review, title: T("Проверок ещё нет", "No checks yet") }),
    makeTask("cd-ok", { title: T("Скрипты после мержа", "The scripts after the merge"), state: "merged", stage: 7, ...PR, pr_state: "merged", step_scripts: scripts("ok", "ok") }),
    makeTask("cd-run", { title: T("Скрипт идёт", "A script runs"), state: "merged", stage: 7, ...PR, pr_state: "merged", step_scripts: scripts("ok", "run") }),
    makeTask("cd-fail", { title: T("Скрипт упал", "A script failed"), state: "merged", stage: 7, ...PR, pr_state: "merged", step_scripts: scripts("ok", "fail", "skip") }),
  ];
}

export const checkProject = (): Project[] => [makeProject({ key: "webshop", name: "webshop", monitor_pid: 1, tasks: checkTasks() })];

/** The headers: the queue runs, waits, stands or cannot be read. */
export function headerProjects(): Project[] {
  const make = (name: string, fields: Partial<Project>) =>
    makeProject({ key: name, name, monitor_pid: 1, concurrency: 2, repo_url: `https://github.com/acme/${name}`, version: "3.4.0", ...fields });
  const folder = { access: "read" as const, roles: [], files: 12, files_capped: false, modified: null };
  return [
    make("running", { tasks: [makeTask("a")] }),
    make("waiting", { tasks: [makeTask("b", { state: "plan_review", stage: 2, needs: T("одобрите план", "approve the plan") })] }),
    make("paused", { tasks: [makeTask("c")], paused: { reasons: ["manual"], kept: [] } }),
    make("kept", { tasks: [makeTask("d")], paused: { reasons: ["trust"], kept: [{ reason: "trust", lifts: T("доверьте папку проекта", "trust the folder of the project") }] } }),
    make("red-base", { tasks: [makeTask("e")], review_hold: { reasons: ["integration_red"], lifts: T("зелёная сборка", "a green build") } as Project["review_hold"] }),
    make("no-monitor", { tasks: [makeTask("f")], monitor_pid: null }),
    make("folders", {
      tasks: [makeTask("g")],
      folders: [
        { ...folder, label: "designs", path: "C:/work/designs", description: T("Макеты", "The designs"), status: "ok" },
        { ...folder, label: "archive", path: "D:/archive", description: "", status: "missing" },
      ],
    }),
    make("empty", {}),
    make("broken", { error: "aiflow.json: unexpected end of file" }),
  ];
}

export const goalWith = (info: Partial<GoalInfo>): Task =>
  makeTask("speed-up", { kind: "goal", title: T("Ускорить витрину", "Make the shop faster"), state: "goal_waiting", goal_info: { state: "waiting", round: 1, max: 5, tasks: 0, finished: 0, text: "", log: [], ...info } });
