import { describe, expect, test } from "vitest";
import { makeProject } from "../testing.ts";
import { dropOf, type DropTarget, listRows, nodeGroups } from "./groups.ts";

const project = (key: string) => makeProject({ key, name: key });
const groups = [
  { id: "g1", name: "Shop", collapsed: false, keys: ["b", "d"] },
  { id: "g2", name: "Tools", collapsed: true, keys: ["c"] },
];

test("a group stands at its first project and keeps the chosen order inside; a collapsed one hides its projects", () => {
  const rows = listRows(["d", "a", "c", "b"].map(project), groups);
  expect(rows.map((row) => (row.kind === "group" ? row.group.id : row.project.key + row.place))).toEqual(["g1", "dinside", "blast", "a", "g2"]);
});

test("nodes are in the order of the state, their projects in the chosen one", () => {
  const on = (key: string, id: string) => makeProject({ key, node: { id } });
  const all = [on("n2/z", "n2"), on("n1/b", "n1"), on("n2/a", "n2")];
  expect(nodeGroups(all, [all[1]!, all[2]!, all[0]!]).map(({ node, projects }) => [node.id, ...projects.map((one) => one.key)])).toEqual([
    ["n2", "n2/a", "n2/z"],
    ["n1", "n1/b"],
  ]);
});

test("a project without a node, also one that cannot be read, stands under a node without a name", () => {
  const all = [makeProject({ key: "n1/a", node: { id: "n1" } }), makeProject({ key: "b", node: null }), makeProject({ key: "c", error: "unreadable" })];
  expect(nodeGroups(all, all).map(({ node, projects }) => [node.id, ...projects.map((one) => one.key)])).toEqual([["n1", "n1/a"], ["", "b", "c"]]);
});

describe("a drop", () => {
  const drop = (key: string, target: DropTarget) => dropOf(groups, key, target, (one) => "abcde".includes(one))?.request ?? null;

  test.each<[string, string, DropTarget, object | null]>([
    ["on a project without a group makes one", "a", { kind: "project", key: "e" }, { op: "join", key: "a", target: "e" }],
    ["on a project of a group joins it", "a", { kind: "project", key: "b" }, { op: "join", key: "a", target: "b" }],
    ["on a group joins it", "b", { kind: "group", id: "g2" }, { op: "join", key: "b", target: "g2" }],
    ["outside leaves the group", "b", { kind: "leave" }, { op: "leave", key: "b" }],
    ["outside without a group is nothing", "a", { kind: "leave" }, null],
    ["on itself is nothing", "a", { kind: "project", key: "a" }, null],
    ["on its own group is nothing", "b", { kind: "group", id: "g1" }, null],
    ["on a neighbour of its group is nothing", "b", { kind: "project", key: "d" }, null],
    ["on a group that is gone is nothing", "a", { kind: "group", id: "gone" }, null],
    ["on a project that is gone is nothing", "a", { kind: "project", key: "zz" }, null],
    ["of a project that is gone is nothing", "zz", { kind: "project", key: "a" }, null],
  ])("%s", (_, key, target, request) => expect(drop(key, target)).toEqual(request));
});
