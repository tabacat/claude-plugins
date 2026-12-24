// What the header of a project, its list of tasks and the cards of the steps say.
import { beforeEach, describe, expect, test } from "vitest";
import { setLang } from "../../../lib/lang.svelte.ts";
import type { GoalInfo, Project, Task } from "../../../lib/types.ts";
import { makeProject, makeTask } from "../testing.ts";
import { goalStep, type GoalTask } from "./goals.ts";
import { boardRows, goalTasks } from "./live.ts";
import { queueView, repoLink, repoUrl } from "./queue.ts";
import { stepSince } from "./steps.ts";

beforeEach(() => setLang("en"));

const ids = (tasks: Task[]) => tasks.map((task) => task.id);
const makeGoal = (id: string, info: Partial<GoalInfo>, fields: Partial<Task> = {}): GoalTask =>
  makeTask(id, { kind: "goal", goal_info: { state: "waiting", round: 1, max: 5, tasks: 0, finished: 0, text: "", log: [], ...info }, ...fields }) as GoalTask;

describe("the queue of a project", () => {
  const view = (fields: Partial<Project>) => queueView(makeProject({ monitor_pid: 7, ...fields }));

  test("it runs, has nothing to do, or waits for the user", () => {
    expect(view({}).chip.text).toBe("No tasks in progress");
    expect(view({ tasks: [makeTask("a", { state: "merged" })] }).chip.kind).toBe("queue-none");
    expect(view({ tasks: [makeTask("a", { needs: "answer" })] }).chip.text).toBe("The queue is waiting for you");
    expect(view({ tasks: [makeTask("a", { needs: "answer" }), makeTask("b")] }).chip.text).toBe("Queue running");
  });

  test("a queue that nothing processes is a failure", () => {
    expect(view({ monitor_pid: null }).alerts).toMatchObject([{ tone: "fail" }]);
    expect(view({}).alerts).toEqual([]);
  });

  test("a pause that the button lifts, and one that it does not", () => {
    const manual = view({ paused: { reasons: ["manual"] } as Project["paused"] });
    expect(manual).toMatchObject({ paused: true, stuck: null, chip: { text: "Queue paused: manual" } });
    const kept = [{ reason: "trust", lifts: "trust the folder" }];
    expect(view({ paused: { reasons: ["trust"], kept } as Project["paused"] }).stuck).toContain("trust the folder");
    const both = view({ paused: { reasons: ["manual", "trust"], kept } as Project["paused"] });
    expect(both.stuck).toBeNull();
    expect(both.alerts).toHaveLength(1);
  });

  test("a red base branch leads to its build; a link that is not http does not", () => {
    const hold = { reasons: ["integration_red"], lifts: "a green build", url: "javascript:alert(1)" } as unknown as Project["review_hold"];
    const red = view({ base: "main", review_hold: hold, repo_url: "https://github.com/acme/webshop" });
    expect(red.chip.text).toContain("main is red");
    expect(red.chip.link?.url).toMatch(/^https:\/\/github\.com\/acme\/webshop\/actions/);
    expect(red.red).not.toBeNull();
    expect(red.alerts.map((alert) => alert.text).join()).toContain("main is red: tasks are planned and written as usual, review and merge — after a green build.");
    expect(view({ review_hold: hold }).chip.link).toBeUndefined();
    expect(repoUrl(makeProject({ repo_url: "javascript:alert(1)" }))).toBe("");
  });

  test("runners that are offline are not a red branch: no failed build and no fix task", () => {
    const hold = { reasons: ["runners_offline"], title: "all CI runners are offline", lifts: "bring the runners back", url: "", rerun: false } as unknown as Project["review_hold"];
    const offline = view({ base: "main", review_hold: hold, repo_url: "https://github.com/acme/webshop" });
    expect(offline.chip).toEqual({ kind: "queue-paused", text: "Review and merge wait: all CI runners are offline", tip: "bring the runners back" });
    expect(offline.alerts.map((alert) => alert.text).join()).not.toContain("red");
    expect(offline.red).toBeNull();
  });

  test("the link to the repository names its owner; only github.com has a picture of the owner", () => {
    const link = (repo_url: string | null) => repoLink(makeProject({ repo_url }));
    expect(link("https://github.com/acme/webshop")).toEqual({
      url: "https://github.com/acme/webshop", owner: "acme", name: "webshop", avatar: "https://github.com/acme.png?size=40",
    });
    expect(link("https://git.example.com/acme/webshop")).toMatchObject({ owner: "acme", avatar: "" });
    for (const none of [null, "javascript:alert(1)", "https://github.com/acme"]) expect(link(none)).toBeNull();
  });
});

describe("the tasks of a project", () => {
  test("goals first, then the newest; the finished ones apart and counted", () => {
    const project = makeProject({
      tasks: [
        makeTask("old", { created_at: "2026-01-01T00:00:00Z" }),
        makeTask("new", { created_at: "2026-01-03T00:00:00Z" }),
        makeGoal("goal", {}, { created_at: "2025-12-01T00:00:00Z" }),
        makeTask("inside", { goal: "goal", goal_round: 1 }),
        makeTask("m1", { state: "merged" }),
        makeTask("m2", { state: "merged" }),
        makeTask("c", { state: "cancelled" }),
      ],
    });
    const rows = boardRows(project);
    expect(ids(rows.active)).toEqual(["goal", "new", "old"]);
    expect(rows.ended).toHaveLength(3);
    expect(rows.endedText).toBe("Finished tasks: 3 (merged 2, cancelled 1)");
  });

  test("a goal shows the tasks of its round and the live ones of the earlier rounds", () => {
    const goal = makeGoal("g", { round: 2 });
    const project = makeProject({
      tasks: [goal, makeTask("done", { goal: "g", goal_round: 1, state: "merged" }), makeTask("late", { goal: "g", goal_round: 1 }), makeTask("now", { goal: "g", goal_round: 2 })],
    });
    expect(ids(goalTasks(project, goal).active).sort()).toEqual(["late", "now"]);
    expect(goalTasks(project, goal).ended).toEqual([]);
  });

  test("the finished tasks of the current round are apart; a merged one with running scripts is not finished", () => {
    const goal = makeGoal("g", { round: 2 });
    const inRound = (id: string, fields: Partial<Task>) => makeTask(id, { goal: "g", goal_round: 2, ...fields });
    const rows = goalTasks(makeProject({
      tasks: [goal, inRound("a", { state: "merged", updated_at: "2026-01-02T00:00:00Z" }), inRound("b", { state: "cancelled", updated_at: "2026-01-03T00:00:00Z" }), inRound("scripts", { state: "merged", scripts_pending: true }), inRound("live", {})],
    }), goal);
    expect(ids(rows.active).sort()).toEqual(["live", "scripts"]);
    expect(ids(rows.ended)).toEqual(["b", "a"]);
    expect(rows.endedText).toBe("Finished tasks: 2 (merged 1, cancelled 1)");
  });

  test("a round without tasks says why", () => {
    const none = (state: string) => {
      const goal = makeGoal("g", { state, round: 2 });
      return goalTasks(makeProject({ tasks: [goal] }), goal).none;
    };
    expect(none("human")).toContain("after your answer");
    expect(none("deciding")).toContain("when the goal session queues them");
    expect(new Set(["human", "deciding", "reached", "waiting", "other"].map(none)).size).toBe(5);
  });
});

describe("the cards of the current steps", () => {
  test("the time is how long the step lasts, else when it began", () => {
    const step = { step: 3, minutes: 12, human_minutes: 0, cycles: {} };
    expect(stepSince(makeTask("a", { steps: [step], state_at: "2026-01-01T00:00:00Z" }))).toMatch(/12/);
    expect(stepSince(makeTask("a", { state_at: "2026-01-01T00:00:00Z" }))).not.toBe("");
  });

  test("a goal tells its round and the last summary, or that it needs the user", () => {
    const log = [{ round: 2, summary: "", tasks: ["a"], running: 1 }, { round: 1, summary: "The frame is ready.", tasks: [] }];
    const goal = makeGoal("g", { round: 2, log });
    const project = makeProject({ tasks: [goal, makeTask("a", { goal: "g", goal_round: 2 })] });
    expect(goalStep(project, goal)).toEqual({ name: "Round 2 of 5", when: "1 task running", note: "The frame is ready." });
    expect(goalStep(project, makeGoal("g", { state: "human" })).name).toBe("The goal needs a human");
  });
});
