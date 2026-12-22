// The order of the left column: groups that the user made (the local panel), nodes (the server), and what a drop does.
import { T } from "../../../lib/lang.svelte.ts";
import type { ActionRequest, Project, ProjectGroup, ProjectNode } from "../../../lib/types.ts";

export type ListRow =
  | { kind: "project"; project: Project; place: "" | "inside" | "last" }
  | { kind: "group"; group: ProjectGroup; projects: Project[] };

/** A group stands where its first project is in the chosen order; its projects keep that order. */
export function listRows(sorted: Project[], groups: ProjectGroup[]): ListRow[] {
  const placed = new Set<ProjectGroup>();
  return sorted.flatMap((project): ListRow[] => {
    const group = groups.find((one) => one.keys.includes(project.key));
    if (!group) return [{ kind: "project", project, place: "" }];
    if (placed.has(group)) return [];
    placed.add(group);
    const projects = sorted.filter((one) => group.keys.includes(one.key));
    const inside = group.collapsed ? [] : projects;
    return [
      { kind: "group", group, projects },
      ...inside.map((one, index): ListRow => ({ kind: "project", project: one, place: index === inside.length - 1 ? "last" : "inside" })),
    ];
  });
}

/** A project that names no node is still shown, under a node without a name. */
const NO_NODE: ProjectNode = { id: "", name: "" };
const nodeOf = (project: Project): ProjectNode => project.node ?? NO_NODE;

/** The nodes in the order of the state, each with its projects in the chosen order. */
export function nodeGroups(all: Project[], sorted: Project[]): { node: ProjectNode; projects: Project[] }[] {
  const nodes = new Map(all.map((project) => [nodeOf(project).id, nodeOf(project)]));
  return [...nodes.values()]
    .map((node) => ({ node, projects: sorted.filter((project) => nodeOf(project).id === node.id) }))
    .filter(({ projects }) => projects.length);
}

export type DropTarget = { kind: "project"; key: string } | { kind: "group"; id: string } | { kind: "leave" };

export interface Drop {
  request: Pick<ActionRequest, "op" | "key" | "target">;
  /** In place of the summary of the target. */
  text: string;
  tip: string;
}

/** Null: the drop changes nothing, or the target is gone. */
export function dropOf(groups: ProjectGroup[], key: string, target: DropTarget, exists: (project: string) => boolean): Drop | null {
  if (!exists(key)) return null;
  const own = groups.find((group) => group.keys.includes(key));
  if (target.kind === "leave")
    return own ? { request: { op: "leave", key }, text: "", tip: T(`Отпустите, чтобы убрать ${key} из группы`, `Release to take ${key} out of the group`) } : null;
  if (target.kind === "project" && (target.key === key || !exists(target.key))) return null;
  const group = target.kind === "group" ? groups.find((one) => one.id === target.id) : groups.find((one) => one.keys.includes(target.key));
  if (group ? group === own : target.kind === "group") return null;
  const request = { op: "join" as const, key, target: target.kind === "group" ? target.id : target.key };
  if (target.kind === "project" && !group)
    return {
      request,
      text: T(`+ ${key} — новая группа`, `+ ${key} — a new group`),
      tip: T(`Отпустите — ${target.key} и ${key} станут группой`, `Release — ${target.key} and ${key} become a group`),
    };
  return {
    request,
    text: T(`+ ${key} в группу`, `+ ${key} to the group`) + (target.kind === "project" ? T(` «${group!.name}»`, ` “${group!.name}”`) : ""),
    tip: T(`Отпустите — ${key} войдёт в группу «${group!.name}»`, `Release — ${key} joins the group “${group!.name}”`),
  };
}
