import { test } from "node:test";
import assert from "node:assert/strict";
import type { JumpListCategory } from "electron";
import { categories, counted, frequent, HALF_LIFE, JumpList, MAX_ITEMS, parseProjects, parseStored, projectItems, texts } from "./jumplist";

const HOUR = 3600_000;
const NOW = Date.UTC(2026, 0, 10);
const SHELL = { program: "C:\\app\\aiflow-desktop.exe", home: "C:\\Users\\a b\\.aiflow", plusIcon: "C:\\app\\plus.ico" };
const EN = texts("en");

const key = (n: number) => n.toString(16).padStart(10, "0");
const project = (n: number) => ({ key: key(n), name: `shop-${n}` });
const projects = (count: number) => Array.from({ length: count }, (_, i) => project(i + 1));

/** The titles of the items, one list for each section. */
const titles = (list: JumpListCategory[]) => list.map((category) => category.items?.map((item) => item.title));

/** A jump list with a file, a clock and a Windows that remember what they were given. */
function windows(file?: string) {
  const state = { file, now: NOW, sets: [] as JumpListCategory[][], writes: 0, removed: [] as string[], results: [] as string[] };
  const start = () => new JumpList({
    shell: SHELL,
    texts: () => EN,
    now: () => state.now,
    read: () => state.file,
    write: (text) => {
      state.file = text;
      state.writes += 1;
    },
    removedArgs: () => state.removed,
    set: (list) => {
      state.sets.push(list);
      state.removed = [];
      return state.results.shift() ?? "ok";
    },
  });
  /** The user removes the project from the list in Windows. */
  const remove = (n: number) => {
    const item = state.sets.at(-1)!.flatMap((category) => category.items ?? []).find(({ title }) => title === `shop-${n}`)!;
    state.removed = [item.args!];
  };
  return { state, start, remove, names: () => titles(state.sets.at(-1)!) };
}

test("a project counts at most once an hour, and an opening is worth half after two weeks", () => {
  const once = counted({}, key(1), NOW);
  assert.deepEqual(once, { [key(1)]: { score: 1, at: NOW } });
  assert.equal(counted(once, key(1), NOW + HOUR - 1), once);
  assert.equal(counted(once, key(1), NOW + HALF_LIFE)[key(1)].score, 1.5);
  // the clock was moved back: the project does not stop to count
  assert.equal(counted(once, key(1), NOW - HOUR)[key(1)].score, 2);
});

test("the often opened projects come first, a left one gives way", () => {
  const stored = {
    projects: projects(3),
    removed: [],
    openings: { [key(2)]: { score: 3, at: NOW - 4 * HALF_LIFE }, [key(3)]: { score: 1, at: NOW } },
  };
  assert.deepEqual(frequent(stored, NOW).map(({ name }) => name), ["shop-3", "shop-2", "shop-1"]);
});

test("free places are filled with the other projects in the order of the panel, up to eight", () => {
  const stored = { projects: projects(12), removed: [key(1)], openings: { [key(12)]: { score: 1, at: NOW } } };
  const names = frequent(stored, NOW).map(({ name }) => name);
  assert.equal(names.length, MAX_ITEMS);
  assert.deepEqual(names, ["shop-12", "shop-2", "shop-3", "shop-4", "shop-5", "shop-6", "shop-7", "shop-8"]);
});

test("the page may send only projects with a key and a name", () => {
  assert.equal(parseProjects("x"), null);
  assert.deepEqual(
    parseProjects([project(1), null, { key: "../x", name: "a" }, { key: key(2) }, { key: key(3), name: "  " }, { ...project(1), name: "again" }, { key: key(4), name: "n".repeat(500) }]),
    [project(1), { key: key(4), name: "n".repeat(120) }],
  );
});

test("a broken file counts as empty, a broken entry is left out", () => {
  const empty = { projects: [], openings: {}, removed: [] };
  for (const text of [undefined, "", "{", "null", "[1]", '{"projects":1,"openings":[1],"removed":"x"}']) assert.deepEqual(parseStored(text), empty);
  const good = { projects: [project(1)], openings: { [key(1)]: { score: 2, at: NOW } }, removed: [key(2)] };
  assert.deepEqual(parseStored(JSON.stringify(good)), good);
  assert.deepEqual(parseStored(JSON.stringify({ ...good, openings: { ...good.openings, x: { score: 1, at: 1 }, [key(3)]: { score: "1" } }, removed: [key(2), 5] })), good);
});

test("the items start the shell of the same home", () => {
  const [section, tasks] = categories(projectItems([project(1)], SHELL, EN), SHELL, EN);
  assert.deepEqual([section.type, section.name], ["custom", "Frequent"]);
  assert.deepEqual([section.items![0].program, section.items![0].args], [SHELL.program, `--project=${key(1)} "--home=C:\\Users\\a b\\.aiflow"`]);
  assert.equal(tasks.type, "tasks");
  assert.deepEqual([tasks.items![0].title, tasks.items![0].args, tasks.items![0].iconPath], ["Add project", '--add-project "--home=C:\\Users\\a b\\.aiflow"', SHELL.plusIcon]);
  // a root folder ends with a \ that must not escape the quote
  assert.equal(projectItems([project(1)], { ...SHELL, home: "D:\\" }, EN)[0].args, `--project=${key(1)} "--home=D:\\\\"`);
});

test("without projects there is only the task, in the language of aiflow", () => {
  assert.deepEqual(titles(categories([], SHELL, texts("ru"))), [["Добавить проект"]]);
});

test("the list and the file are written only when they change", () => {
  const { state, start, names } = windows();
  const list = start();
  list.setProjects(projects(2));
  assert.deepEqual(names(), [["shop-1", "shop-2"], ["Add project"]]);
  list.setProjects(projects(2));
  assert.deepEqual([state.sets.length, state.writes], [1, 1]);

  list.opened(key(1)); // counted, but the order stays
  assert.deepEqual([state.sets.length, state.writes], [1, 2]);
  list.opened(key(1));
  assert.deepEqual([state.sets.length, state.writes], [1, 2]);

  list.setProjects([{ key: key(2), name: "renamed" }]); // one is removed from aiflow, one is renamed
  assert.deepEqual(names(), [["renamed"], ["Add project"]]);
  assert.deepEqual(parseStored(state.file).openings, {});
});

test("the counts outlive the shell, and a new one sets the list again", () => {
  const { state, start, names } = windows();
  const first = start();
  first.setProjects(projects(2));
  first.opened(key(2));
  start().setProjects(projects(2));
  assert.equal(state.sets.length, 3);
  assert.deepEqual(names(), [["shop-2", "shop-1"], ["Add project"]]);
});

test("a project that the user removed from the list stays out until it is opened", () => {
  const { state, start, remove, names } = windows();
  const list = start();
  list.setProjects(projects(2));
  remove(1);
  list.setProjects(projects(2));
  assert.deepEqual(names(), [["shop-2"], ["Add project"]]);
  start().setProjects(projects(3));
  assert.deepEqual(names(), [["shop-2", "shop-3"], ["Add project"]]);

  // removed and opened before the shell heard of it: Windows first gets a list without the item
  const again = start();
  again.setProjects(projects(3));
  remove(2);
  const before = state.sets.length;
  again.opened(key(2));
  assert.deepEqual(state.sets.slice(before).map(titles), [
    [["shop-3"], ["Add project"]],
    [["shop-2", "shop-3"], ["Add project"]],
  ]);
});

test("Windows refuses sections: the projects are above the task", () => {
  const { state, start, names } = windows();
  state.results = ["customCategoryAccessDeniedError"];
  const list = start();
  list.setProjects(projects(1));
  assert.deepEqual(names(), [["shop-1", "Add project"]]);
  list.setProjects(projects(1));
  assert.equal(state.sets.length, 2);
});

test("a list that Windows did not take is set again at the next change", () => {
  const { state, start } = windows();
  state.results = ["genericError"];
  const list = start();
  list.setProjects(projects(1));
  list.setProjects(projects(1));
  assert.equal(state.sets.length, 2);
});

test("a message of the page that is not valid changes nothing", () => {
  const { state, start } = windows();
  const list = start();
  list.setProjects({ key: key(1) });
  list.opened("../x");
  list.opened(5);
  assert.deepEqual([state.sets.length, state.writes], [0, 0]);
});
