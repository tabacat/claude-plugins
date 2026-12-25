import { beforeEach, describe, expect, test } from "vitest";
import { type FixtureName, fixture } from "../../../fixtures/index.ts";
import { setLang } from "../../../lib/lang.svelte.ts";
import { isEnded } from "../../../lib/tasks.ts";
import type { PanelState, Project, SessionStep, Task } from "../../../lib/types.ts";
import { makeProject, makeState, makeTask } from "../testing.ts";
import { accessOf } from "./access.ts";
import { baseChip, bucketOf, cdChip, groupChip, prChip, prView, scriptsChip, scriptsView } from "./ci.ts";
import { Deps, refOf } from "./deps.ts";
import { currentRound, goalCard, goalNeedsYou, isGoal, isGoalChild, roundCount, roundResult, roundRows, type GoalTask } from "./goals.ts";
import { describe as describeTask, lookOf } from "./look.ts";
import { countTasks, currentSteps, depsOf, groupSummary, liveTasks, projectSummary } from "./live.ts";
import { headSession, opensOtherStep, stepCard, stepNumber, stepRows, stepSpent, terminalSession } from "./steps.ts";
import { afterChanges, afterOptions, menuActions, pathsIn, shortOrigin, waitActions } from "./tasks.ts";

const local = accessOf("local");
const server = accessOf("server");
beforeEach(() => setLang("en"));

const alone = (task: Task, others: Task[] = []) => {
  const project = makeProject({ tasks: [task, ...others] });
  return lookOf(new Deps(makeState([project])), project, task);
};

describe("what a task is now", () => {
  test.each<[string, Partial<Task>, string]>([
    ["merged", { state: "merged" }, "merged"],
    ["done", { state: "done" }, "ok"],
    ["answered", { state: "answered" }, "ok"],
    ["cancelled", { state: "cancelled", needs: "old text" }, "cancelled"],
    ["stuck, also when it is paused", { state: "needs_human", hold: { at: "", reason: "" }, needs: "help" }, "fail"],
    ["paused, also when it waits for the user", { state: "plan_review", hold: { at: "", reason: "" }, needs: "plan" }, "hold"],
    ["waits for the permission at a limit", { state: "in_progress", limit_hold: { provider: "claude", role: "worker", at: "" } }, "hold"],
    ["asks the user while the permission is missing", { state: "plan_review", needs: "plan", limit_hold: { provider: "claude", role: "planner", at: "" } }, "wait"],
    ["waits for the user", { state: "plan_review", needs: "plan" }, "wait"],
    ["new", { state: "new" }, "queue"],
    ["approved", { state: "approved" }, "queue"],
    ["works", { state: "in_progress" }, "run"],
    ["a state of a newer service", { state: "teleporting" }, "run"],
  ])("%s", (_, fields, kind) => expect(alone(makeTask("a", fields)).kind).toBe(kind));

  test("a queued task that waits for others has the colour of the worst one", () => {
    const wait = makeTask("asks", { state: "plan_review", needs: "a plan" });
    const run = makeTask("runs", { state: "in_progress" });
    const gone = makeTask("gone", { state: "cancelled" });
    const task = (waits_for: string[]) => makeTask("a", { state: "new", waits_for });
    const all = [wait, run, gone];
    expect(alone(task(["runs"]), all)).toMatchObject({ kind: "blocked", worst: "run" });
    expect(alone(task(["runs", "asks"]), all)).toMatchObject({ worst: "wait" });
    expect(alone(task(["asks", "gone (cancelled)", "runs"]), all)).toMatchObject({ worst: "fail" });
    expect(alone(task(["nobody"]), all)).toMatchObject({ kind: "blocked", worst: "" });
    // Only before the start: a working task is not blocked.
    expect(alone(makeTask("a", { state: "in_progress", waits_for: ["asks"] }), all).kind).toBe("run");
  });

  test("the text says what to do, what happens, or nothing for an unknown state", () => {
    const text = (fields: Partial<Task>) => {
      const task = makeTask("a", fields);
      return describeTask(task, alone(task));
    };
    expect(text({ state: "needs_human", needs: "tests fail", action: "fix them" })).toBe("Tests fail\nWhat to do: fix them");
    expect(text({ state: "in_progress", activity: "runs the tests" })).toBe("Runs the tests");
    const held = { limit_hold: { provider: "claude", role: "worker", at: "" }, activity: "waits for your permission: the limit of Claude" };
    expect(text({ state: "new", ...held })).toBe("Waits for your permission: the limit of Claude");
    // the user pressed "Retry": the text says why the task is still here
    expect(text({ state: "needs_human", needs: "tests fail", ...held })).toBe("Tests fail\nWaits for your permission: the limit of Claude");
    expect(text({ state: "in_review", rounds: 2, max_rounds: 5 })).toContain("round 2 of 5");
    expect(text({ state: "teleporting" })).toBe("");
  });

  test.each<[string, Task["state"], string]>([
    ["its own session works", "in_progress", "no connection"],
    ["the reviewer goes on", "ready", "running"],
    ["it is stuck", "needs_human", "stuck"],
  ])("a lost connection shows on a task when %s", (_, state, word) => {
    const task = makeTask("a", { state, needs: state === "needs_human" ? "no CI" : null, session_error: { text: "fetch failed", at: "2026-01-01T10:00:00Z" } });
    const look = alone(task);
    expect(look.word).toBe(word);
    expect(describeTask(task, look)).toMatch(/^The connection to the API was lost at .+, the agent's session stopped\n./);
  });

  test("another session error is told with its text and keeps the word", () => {
    const task = makeTask("a", { session_error: { text: "prompt is too long", at: "2026-01-01T10:00:00Z" } });
    expect(alone(task).word).toBe("running");
    expect(describeTask(task, alone(task))).toContain("ended with an error at");
    expect(describeTask(task, alone(task))).toContain("prompt is too long");
  });
});

describe("dependencies", () => {
  const web = makeProject({
    key: "web",
    name: "webshop",
    repo: "acme/webshop",
    tasks: [makeTask("a", { depends_on: ["b"] }), makeTask("b", { depends_on: ["lib/core"] }), makeTask("side"), makeTask("late", { state: "merged", depends_on: ["b"] })],
  });
  const lib = makeProject({
    key: "lib-key",
    name: "lib",
    tasks: [makeTask("core"), makeTask("client", { state: "new", depends_on: ["acme/webshop/a"], waits_for: ["acme/webshop/a", "other/x (Publish is running)", "ghost"] })],
  });
  const deps = new Deps(makeState([web, lib]));

  test("a name leads to the same project, to another one by name or repository, or to none", () => {
    const [a, x, ghost] = deps.blockers(lib, lib.tasks![1]!);
    expect(a).toMatchObject({ ref: "web|a", id: "a", sameProject: false, kind: "run", note: "" });
    expect(x).toMatchObject({ ref: null, id: "x", kind: "none", note: "Publish is running" });
    expect(ghost).toMatchObject({ ref: "lib-key|ghost", sameProject: true, task: null, kind: "none" });
    expect(deps.taskOf(web, "lib/core")?.id).toBe("core");
  });

  test("related tasks are the whole chain in both directions, not the neighbours of neighbours", () => {
    expect(deps.related("web|a")).toEqual(new Set(["web|a", "web|b", "lib-key|core", "lib-key|client"]));
    expect(deps.related("web|side")).toEqual(new Set(["web|side"]));
  });

  test("a cycle ends", () => {
    const project = makeProject({ tasks: [makeTask("a", { depends_on: ["b"] }), makeTask("b", { depends_on: ["a"] })] });
    expect(new Deps(makeState([project])).related(refOf(project.key, "a")).size).toBe(2);
  });

  test("only live tasks count as held", () => {
    expect(deps.held("web|b").map(({ task }) => task.id)).toEqual(["a"]);
  });
});

describe("steps and sessions", () => {
  const session = (key: string, step: number, more: Partial<SessionStep> = {}): SessionStep => ({
    key, step, kind: "claude", sid: `sid-${key}`, role: "worker", round: null, half: null, label: "", started_at: null, state: "done", ...more,
  });
  const steps = (items: SessionStep[], rounds: Task["session_steps"]["rounds"] = []) => ({ items, rounds });
  const reviewed = makeTask("a", {
    state: "in_review",
    stage: 5,
    skipped: [2],
    session_steps: steps(
      [
        session("plan", 1, { role: "planner" }),
        session("code", 3),
        session("r1", 5, { kind: "reviewer", role: "reviewer", half: "review", round: 1 }),
        session("f1", 5, { half: "fix", round: 1 }),
        session("r2", 5, { kind: "reviewer", role: "reviewer", half: "review", round: 2, state: "working" }),
      ],
      [
        { n: 1, review: { key: "r1", state: "done" }, fix: { key: "f1", state: "done" }, approved: false },
        { n: 2, review: { key: "r2", state: "run" }, fix: null, approved: false },
      ],
    ),
  });

  test("the number of a step does not count the skipped ones", () => {
    expect(stepNumber(reviewed)).toEqual({ n: 5, total: 7 });
    expect(stepNumber({ ...reviewed, stage: 42 })).toBeNull();
    expect(stepNumber({ ...reviewed, skipped: [5] })).toBeNull();
  });

  test("the head opens the last session of the step, else of the task; a terminal only one of Claude", () => {
    expect(headSession(reviewed, local)?.key).toBe("r2");
    expect(headSession({ ...reviewed, stage: 6 }, local)?.key).toBe("r2");
    expect(terminalSession(reviewed, local)).toBe("sid-f1");
    expect(headSession(reviewed, server)).toBeNull();
  });

  test("the discussion of a plan opens its planner, not the reviewer that started later", () => {
    const planner = (state: string) => [session("p", 1, { role: "planner", state }), session("v", 1, { kind: "reviewer", role: "reviewer" })];
    const own = { role: "planner", id: "sid-p", state: "", waiting: false };
    for (const state of ["waiting", "idle"]) {
      const task = makeTask("a", { state: "plan_review", stage: 2, session: own, session_steps: steps(planner(state)) });
      expect(headSession(task, local)?.key).toBe("p");
      expect(stepCard(task, local).session?.key).toBe("p");
    }
  });

  test("a session that waits for the user goes before a later one of the step", () => {
    const items = [session("code", 3, { state: "waiting" }), session("r1", 5, { kind: "reviewer", role: "reviewer", half: "review", round: 1 })];
    const own = { role: "worker", id: "sid-code", state: "", waiting: true };
    const task = makeTask("a", { state: "in_review", stage: 5, session: own, session_steps: steps(items) });
    expect(headSession(task, local)?.key).toBe("code");
    expect(stepCard(task, local).session?.key).toBe("code");
    items[0]!.state = "idle";
    expect(headSession(task, local)?.key).toBe("r1");
  });

  test("a task that needs a human opens its own session, also after the turn of that session ended", () => {
    const items = [session("code", 3, { state: "idle" }), session("r2", 5, { kind: "reviewer", role: "reviewer", half: "review", round: 2, state: "failed" })];
    const own = { role: "worker", id: "sid-code", state: "done", waiting: false };
    const task = makeTask("a", { state: "needs_human", stage: 5, session: own, session_steps: steps(items) });
    expect(headSession(task, local)?.key).toBe("code");
    expect(stepCard(task, local).session?.key).toBe("code");
    expect(headSession({ ...task, session: null }, local)?.key).toBe("r2");
  });

  test("the card names the model that works on the step, not the one of a finished earlier step", () => {
    const model = (fields: Partial<Task>, ...items: SessionStep[]) => stepCard(makeTask("a", { session_steps: steps(items), ...fields }), local).model;
    const planner = session("p", 1, { role: "planner", model: "opus" });
    const code = session("code", 3, { model: "claude-sonnet-5-5" });
    expect(model({ stage: 3 }, planner, code)).toBe("sonnet-5-5");
    expect(model({ state: "plan_review", stage: 2 }, planner)).toBe("opus");
    expect(model({ state: "approved", stage: 3 }, planner)).toBe("");
    expect(model({ state: "ready", stage: 4 }, planner, { ...code, state: "idle" })).toBe("");
    const waits = { role: "worker", id: "sid-code", state: "", waiting: true };
    expect(model({ state: "in_review", stage: 5, session: waits }, { ...code, state: "waiting" })).toBe("sonnet-5-5");
    expect(model({ state: "merged", stage: 7 }, session("s", 7, { model: "opus" }))).toBe("");
    expect(model({ stage: 3 }, session("old", 3))).toBe(""); // an older service does not tell it
  });

  test.each([
    [{ tool: "claude", model: "opus", effort: "high" }, "claude/opus · high"],
    [{ tool: "claude", model: "claude-sonnet-5-5", effort: null }, "claude/sonnet-5-5"],
    [{ tool: "antigravity", model: "claude-sonnet-5-5", effort: "low" }, "antigravity/claude-sonnet-5-5 · low"],
    [{ tool: "codex", model: null, effort: "medium" }, "codex · medium"],
    [{ tool: "qwen", model: null, effort: null }, "qwen"],
  ])("the card names the CLI, the model and the effort: %o", (fields, text) => {
    expect(stepCard(makeTask("a", { stage: 3, session_steps: steps([session("code", 3, fields)]) }), local).model).toBe(text);
  });

  test("the card of the review has the rounds by halves and the coding session", () => {
    const card = stepCard(reviewed, local);
    expect(card.leads.map((mark) => mark.key)).toEqual(["code"]);
    expect(card.rounds.map((round) => round.halves.map((half) => half.text))).toEqual([["review ✓", "fixes ✓"], ["review ●", "fixes"]]);
    expect(card.rounds[1]!.halves[1]!.key).toBeNull();
    const approved = { ...reviewed, session_steps: steps([], [{ n: 1, review: { key: "r1", state: "done" }, fix: null, approved: true }]) };
    expect(stepCard(approved, local).rounds[0]!.halves.map((half) => half.tone)).toEqual(["done", "ok"]);
  });

  test("the plan and its reviews are at hand during the discussion", () => {
    const plan = [session("p", 1, { role: "planner" }), session("v1", 1, { kind: "reviewer" }), session("v2", 1, { kind: "reviewer" })];
    expect(stepCard(makeTask("a", { stage: 2, session_steps: steps(plan) }), local).leads.map((mark) => mark.label)).toEqual(["plan", "plan review 1", "plan review 2"]);
    expect(stepCard(makeTask("a", { stage: 1, session_steps: steps(plan.slice(0, 1)) }), local).leads).toEqual([]);
  });

  test("the design and the first plan are at hand while the new planner works", () => {
    const list = [session("p1", 1, { role: "planner" }), session("d", 1, { role: "designer" }), session("p2", 1, { role: "planner" })];
    const card = stepCard(makeTask("a", { stage: 1, session_steps: steps(list) }), local);
    expect(card.leads.map((mark) => [mark.key, mark.label])).toEqual([["d", "design"], ["p2", "plan"]]);
    // the designer alone: the card itself opens it
    expect(stepCard(makeTask("a", { stage: 1, state: "designing", session_steps: steps([list[1]!]) }), local).leads).toEqual([]);
  });

  test("on the server nothing opens a session", () => {
    const card = stepCard(reviewed, server);
    expect([card.session, card.leads, card.rounds.flatMap((round) => round.halves.flatMap((half) => half.key ?? []))]).toEqual([null, [], []]);
  });

  test("the window has every step that is not skipped, with one current", () => {
    const rows = stepRows(reviewed, alone(reviewed), local);
    expect(rows.map((row) => row.name)).not.toContain("Discussion");
    expect(rows.filter((row) => row.when === "current").map((row) => row.name)).toEqual(["Review"]);
    expect(rows.find((row) => row.name === "Review")!.links.map((link) => link.label)).toEqual(["r1 review ✓", "r1 fixes ✓", "r2 review ●"]);
    const merged = { ...reviewed, state: "merged", stage: 7 };
    expect(stepRows(merged, alone(merged), local).every((row) => row.when === "past")).toBe(true);
    expect(stepRows({ ...reviewed, skipped: [0, 1, 2, 3, 4, 6, 7] }, alone(reviewed), local)).toEqual([]);
  });

  test("a session of another step is open in the console", () => {
    expect(opensOtherStep(reviewed, "code", local)).toBe(true);
    expect(opensOtherStep(reviewed, "r1", local)).toBe(false);
    expect(opensOtherStep(reviewed, "", local)).toBe(false);
  });

  test("the time of a step tells how much of it waited for the user", () => {
    const task = makeTask("a", { steps: [{ step: 3, minutes: 60, human_minutes: 20, cycles: { worker: 7 } }] });
    expect(stepSpent(task, 3)).toBe("Coding: 60 min (20 min of it waiting for you) · model cycles: worker 7");
    expect(stepSpent(task, 4)).toBe("");
  });
});

describe("goals", () => {
  const goal = (info: Partial<GoalTask["goal_info"]>, fields: Partial<Task> = {}): GoalTask =>
    makeTask("g", { kind: "goal", state: "goal_waiting", goal_info: { state: "waiting", round: 2, max: 5, tasks: 0, finished: 0, text: "", log: [], ...info }, ...fields }) as GoalTask;
  const child = (id: string, state: string, goal_round: number) => makeTask(id, { goal: "g", goal_round, state });

  test("a deciding goal shows the next round, but never one over the limit", () => {
    expect(currentRound(goal({ state: "waiting" }))).toBe(2);
    expect(currentRound(goal({ state: "deciding" }))).toBe(3);
    expect(currentRound(goal({ state: "deciding", round: 5 }))).toBe(5);
    expect(currentRound(goal({ state: "human" }, { state: "goal_working" }))).toBe(3);
    expect(currentRound(goal({ state: "human" }, { state: "needs_human" }))).toBe(2);
    expect(currentRound(goal({ round: 0 }))).toBe(1);
  });

  test("a round without an entry in the log is counted from the tasks", () => {
    const one = goal({});
    const project = makeProject({ tasks: [one, child("a", "merged", 2), child("b", "in_progress", 2), child("c", "needs_human", 2), child("d", "cancelled", 2), child("old", "merged", 1)] });
    expect(roundCount(project, one, 2)).toMatchObject({ total: 4, merged: 1, running: 1, human: 1 });
    expect(roundResult(roundCount(project, one, 2))).toBe("1 running");
    expect(roundResult({ ...roundCount(project, one, 2), running: 0 })).toBe("waits for a human");
    expect(roundResult({ ...roundCount(project, one, 2), running: 0, human: 0 })).toBe("1 of 4 merged");
    expect(roundResult(roundCount(project, one, 9), true)).toBe("waits for a human");
  });

  test("rounds go to the limit while the goal runs and end with it", () => {
    const rows = (one: GoalTask) => roundRows(makeProject({ tasks: [one] }), one).map((row) => row.when);
    expect(rows(goal({}))).toEqual(["past", "current", "future", "future", "future"]);
    expect(rows(goal({ state: "stopped" }))).toEqual(["past", "current"]);
    expect(rows(goal({ state: "reached" }))).toEqual(["past", "past"]);
  });

  test("the tasks of a goal are inside it; one that outlives the goal is on the board", () => {
    const done = child("done", "merged", 1);
    const live = child("live", "in_progress", 2);
    const inside = (one: Task, task: Task) => isGoalChild(makeProject({ tasks: [one, task] }), task);
    expect([inside(goal({}), done), inside(goal({}), live)]).toEqual([true, true]);
    const ended = goal({ state: "stopped" }, { state: "cancelled" });
    expect([inside(ended, done), inside(ended, live)]).toEqual([true, false]);
    expect(isGoalChild(makeProject({ tasks: [live] }), live)).toBe(false);
  });

  test.each<FixtureName>(["goal", "goalhuman", "goalout", "goaldeciding", "goalreached"])("the demo %s has a card with a name and a note", (name) => {
    const [project] = fixture(name).projects;
    const one = project!.tasks!.find(isGoal)!;
    const card = goalCard(project!, one);
    expect(card.name && card.when && card.note).toBeTruthy();
    expect(goalNeedsYou(one)).toBe(name === "goalhuman" || name === "goalout");
  });
});

describe("checks", () => {
  const job = (status: string, more: object = {}) => ({ status, name: status, workflow: "CI", event: "push", note: null, started_at: null, completed_at: null, run_id: null, url: null, ...more });
  const checked = (...jobs: ReturnType<typeof job>[]) => makeTask("a", { pr: 7, ci_checks: { sha: "0123456789", started_at: null, url: "javascript:alert(1)", jobs } });

  test("every status has a group, an unknown one waits", () => {
    expect(["timed_out", "in_progress", "action_required", "success", "cancelled", "neutral", "queued", "later"].map(bucketOf)).toEqual(["fail", "run", "action", "ok", "cancel", "skip", "queue", "queue"]);
  });

  test("the chip is red with one failed check, runs while one waits, and does not count the skipped", () => {
    expect(prChip(makeTask("a")).state).toBe("wait");
    expect(prChip(checked(job("failure"), job("in_progress"))).state).toBe("fail");
    expect(prChip(checked(job("success"), job("queued"))).state).toBe("run");
    expect(prChip(checked(job("success"), job("skipped")))).toMatchObject({ state: "ok", label: "CI checks: checks passed (1 of 1 passed)" });
  });

  test("the window groups the jobs, drops a link that is not http and offers a rerun only for a failed run", () => {
    const view = prView(checked(job("success"), job("failure", { run_id: 5, started_at: "2026-01-01T00:00:00Z", completed_at: "2026-01-01T00:01:05Z" }), job("success", { workflow: null, event: null })));
    expect(view).toMatchObject({ title: "CI · PR #7", sha: "0123456", url: null, failedRuns: true, counts: [["fail", 1], ["ok", 2]] });
    expect(view.groups.map((group) => [group.name, group.event, group.rows.length])).toEqual([["CI", "push", 2], ["statuses", "", 1]]);
    expect(view.groups[0]!.rows[1]!.status).toBe("failed · 1 min 5 s");
    expect(prView(checked(job("failure"))).failedRuns).toBe(false);
  });

  const withCi = (key: string, state: "ok" | "fail" | "run", states: string[] = []) =>
    makeProject({ key, base_ci: { state, branch: "main", sha: "", checked_at: "", url: null, workflows: states.map((one) => ({ name: one, state: one, at: null, url: null })) } });

  test("a branch without a list of workflows has one check; a group has the worst state and the sum", () => {
    expect(baseChip(withCi("a", "ok"))!.counts).toEqual({ ok: 1 });
    expect(baseChip(makeProject())).toBeNull();
    expect(groupChip([withCi("a", "ok", ["ok", "ok"]), withCi("b", "run", ["run", "ok"]), makeProject()])).toMatchObject({ state: "run", counts: { ok: 3, run: 1 } });
    expect(groupChip([withCi("a", "run"), withCi("b", "fail")])!.state).toBe("fail");
    expect(groupChip([makeProject()])).toBeNull();
    expect(cdChip(makeProject({ cd: "running" }))).toMatchObject({ state: "run", mark: "…" });
  });

  test("a script can run again when nothing is busy, and has output once it started", () => {
    const script = (status: string, code: number | null = null) => ({ cmd: `run ${status}`, status, code, started: null, at: null, log: true });
    const task = makeTask("a", { step_scripts: [{ hook: "after_merge", step: 6, status: "fail", busy: false, scripts: [script("fail", 2), script("wait")] }] });
    expect(scriptsChip(task)).toMatchObject({ state: "fail", mark: "✗" });
    const rows = scriptsView(task, false)!.groups[0]!.rows;
    expect(rows.map((row) => row.script)).toEqual([{ index: 0, output: true, busy: false }, { index: 1, output: false, busy: false }]);
    expect(rows[0]!.note).toBe("failed · code 2");
    expect(scriptsView(task, true)!.groups[0]!.rows.every((row) => row.script!.busy)).toBe(true);
    expect(scriptsChip(makeTask("a"))).toBeNull();
  });
});

describe("counts and the order of the current steps", () => {
  const all = { scoped: false, project: "", group: "", projectSort: "name" } as const;

  test.each<FixtureName>(["board", "rows", "goal", "goalhuman", "goalout"])("in %s the counts of the projects and the cards agree", (name) => {
    const state = fixture(name);
    const cards = currentSteps(state, all);
    const counts = state.projects.map((project) => countTasks(liveTasks(depsOf(state), project)));
    expect(counts.reduce((sum, one) => sum + one.needs, 0)).toBe(cards.filter((card) => card.group === "wait").length);
    expect(counts.reduce((sum, one) => sum + one.live, 0)).toBe(cards.filter((card) => !isGoal(card.task)).length);
    expect(cards.length).toBe(state.projects.flatMap((project) => project.tasks ?? []).filter((task) => !isEnded(task)).length);
  });

  test("goals first, then what is stuck, then by project and the newest", () => {
    const at = (day: number) => ({ created_at: `2026-01-0${day}T00:00:00Z` });
    const b = makeProject({ key: "b", name: "b", tasks: [makeTask("b-wait", { state: "plan_review", needs: "x" }), makeTask("b-stuck", { state: "needs_human" })] });
    const a = makeProject({ key: "a", name: "a", tasks: [makeTask("a-old", { ...at(1) }), makeTask("a-new", { ...at(2) }), makeTask("a-held", { state: "plan_review", needs: "x", hold: { at: "", reason: "" } }), makeTask("a-queue", { state: "new" })] });
    const state = makeState([b, a]);
    expect(currentSteps(state, all).map((card) => card.task.id)).toEqual(["b-stuck", "a-held", "b-wait", "a-new", "a-old", "a-queue"]);
    expect(currentSteps(state, { ...all, scoped: true, project: "b" }).map((card) => card.task.id)).toEqual(["b-stuck", "b-wait"]);
    state.project_groups = [{ id: "g", name: "G", collapsed: false, keys: ["a"] }];
    expect(currentSteps(state, { ...all, scoped: true, group: "g" })).toHaveLength(4);
  });

  test("the summary of a project is the most important thing", () => {
    const summary = (fields: Partial<Project>) => {
      const project = makeProject(fields);
      return projectSummary(project, countTasks(liveTasks(new Deps(makeState([project])), project)));
    };
    const tasks = [makeTask("a", { state: "plan_review", needs: "x" }), makeTask("b")];
    const paused = { reasons: ["manual"], kept: [] };
    const hold = { reasons: ["integration_red"], at: "", rerun: false, lifts: "", url: null };
    expect(summary({ error: "no folder", tasks, paused }).text).toBe("no folder");
    expect(summary({ tasks, paused, review_hold: hold }).text).toBe("queue paused");
    expect(summary({ tasks, review_hold: hold })).toEqual({ tone: "fail", text: "main is red" });
    const offline = { ...hold, reasons: ["runners_offline"], title: "all CI runners are offline" };
    expect(summary({ tasks, review_hold: offline })).toEqual({ tone: "wait", text: "all CI runners are offline" });
    expect(summary({ tasks })).toEqual({ tone: "wait", text: "waiting for you: 1 of 2" });
    expect(summary({ tasks: [makeTask("b")] }).text).toBe("tasks: 1");
    expect(summary({})).toEqual({ tone: "none", text: "no tasks" });
  });

  test("the summary of a group names its red branches", () => {
    const red = makeProject({ name: "api", review_hold: { reasons: [], at: "", rerun: false, lifts: "", url: null } });
    expect(groupSummary([red, makeProject()], countTasks([])).text).toBe("api: the branch is red");
  });

  test("a group whose runners are offline is not red; a red branch comes first", () => {
    const held = (name: string, title?: string) => makeProject({ name, review_hold: { reasons: [], at: "", rerun: false, lifts: "", url: null, title } });
    const offline = [held("api", "all CI runners are offline"), held("shop", "all CI runners are offline"), held("web", "GitHub Actions outage")];
    expect(groupSummary(offline, countTasks([]))).toEqual({ tone: "wait", text: "api, shop: all CI runners are offline; web: GitHub Actions outage" });
    expect(groupSummary([...offline, held("lib")], countTasks([]))).toEqual({ tone: "fail", text: "lib: the branch is red" });
  });
});

describe("what the user can do", () => {
  test("a plan is approved without questions and answered with them", () => {
    const plan = makeTask("a", { state: "plan_review", needs: "plan", session: { role: "planner", id: "s", state: "", waiting: true } });
    expect(waitActions(plan, local)).toEqual(["approve", "open"]);
    expect(waitActions({ ...plan, questions: ["Which one?"] }, local)).toEqual(["answer"]);
    expect(waitActions({ ...plan, questions: ["Which one?"] }, server)).toEqual([]);
    expect(waitActions(plan, server)).toEqual(["approve"]);
    expect(waitActions({ ...plan, plan_approved: true }, server)).toEqual([]);
  });

  test("paths are offered for the protected paths of the queue, not for a refusal of the model", () => {
    const stuck = (needs: string) => waitActions(makeTask("a", { state: "needs_human", needs }), local);
    expect(stuck("it needs the protected path `db/**`")).toEqual(["retry", "paths"]);
    expect(stuck("Permission denied: a protected file")).toEqual(["retry"]);
    expect(waitActions(makeTask("a", { state: "needs_human", asks_paths: true }), server)).toEqual(["retry"]);
  });

  test("the menu follows the state and the mode", () => {
    const task = makeTask("a", { state: "in_progress", reviewer_session: "r", asks_paths: true });
    expect(menuActions(task, local, "sid")).toEqual([["reviewer", "terminal"], ["paths", "files", "amend", "pause"], ["cancel"]]);
    expect(menuActions(task, server, "sid")).toEqual([["amend", "pause"], ["cancel"]]);
    expect(menuActions({ ...task, state: "new", hold: { at: "", reason: "" } }, server, "")).toEqual([["after", "amend", "resume"], ["cancel"]]);
    expect(menuActions({ ...task, state: "merged" }, server, "sid")).toEqual([]);
  });

  test("paths in quotes become suggestions", () => {
    expect(pathsIn("needs `db/migrations/` and \"./src/app.ts\", `db/migrations/`, not `word`")).toEqual(["db/migrations/**", "src/app.ts"]);
    expect(pathsIn(null)).toEqual([]);
  });

  test("each change of the dependencies is one request", () => {
    expect(afterChanges(["a", "b"], ["b", "lib/c", "lib/c"])).toEqual(["lib/c", "-a"]);
    const task = makeTask("t", { depends_on: ["old", "lib/x"] });
    const project = makeProject({ tasks: [task, makeTask("old", { state: "merged" }), makeTask("live"), makeTask("ended", { state: "merged" })] });
    expect(afterOptions(new Deps(makeState([project])), project, task).map((one) => [one.id, one.chosen, one.label === null])).toEqual([
      ["old", true, false],
      ["live", false, false],
      ["lib/x", true, true],
    ]);
  });

  test.each([
    ["https://github.com/acme/webshop.git", "github.com/acme/webshop"],
    ["git@github.com:acme/webshop.git", "github.com/acme/webshop"],
    ["ssh://git@git.acme.test:2222/webshop", "git.acme.test:2222/webshop"],
  ])("the origin %s", (url, short) => expect(shortOrigin(url)).toBe(short));
});

test("a project that cannot be read has no tasks", () => {
  const state: PanelState = makeState([{ key: "x", name: "x", error: "no folder" }]);
  expect(currentSteps(state, { scoped: false, project: "", group: "", projectSort: "name" })).toEqual([]);
});
