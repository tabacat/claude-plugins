// Which task waits for which. `depends_on` has "id" for a task of the same project and "project/id" for another one,
// where the project is its name or its repository.
import { isEnded } from "../../../lib/tasks.ts";
import type { PanelState, Project, Task } from "../../../lib/types.ts";

/** One task in the whole panel: project key and task id. */
export type Ref = string;

export const refOf = (project: string, task: string): Ref => `${project}|${task}`;

export function splitRef(ref: Ref): { project: string; task: string } {
  const at = ref.lastIndexOf("|");
  return { project: ref.slice(0, at), task: ref.slice(at + 1) };
}

export interface Place {
  project: Project;
  task: Task;
  ref: Ref;
}

export type BlockerKind = "fail" | "wait" | "run" | "hold" | "done" | "none";

/** A task that holds another one in the queue. */
export interface Blocker {
  /** As the queue names it, without the note. */
  name: string;
  /** What the queue adds in brackets: "cancelled", "Publish is running". */
  note: string;
  id: string;
  /** Null: the project is not in the panel. */
  ref: Ref | null;
  sameProject: boolean;
  task: Task | null;
  kind: BlockerKind;
}

const RANK: Partial<Record<BlockerKind, number>> = { fail: 3, wait: 2, run: 1 };

/** The blocker that needs the user most: it colours the card. Empty when none is failed, waiting or running. */
export function worstBlocker(blockers: Blocker[]): "fail" | "wait" | "run" | "" {
  const [worst] = blockers.filter((one) => RANK[one.kind]).sort((a, b) => RANK[b.kind]! - RANK[a.kind]!);
  return (worst?.kind as "fail" | "wait" | "run" | undefined) ?? "";
}

function blockerKind(task: Task | null): BlockerKind {
  if (!task) return "none";
  if (task.state === "cancelled" || task.state === "needs_human") return "fail";
  if (["merged", "done", "answered"].includes(task.state)) return "done";
  if (task.needs) return "wait";
  return task.hold || task.limit_hold || ["new", "approved", "ready"].includes(task.state) ? "hold" : "run";
}

/** The dependencies between all loaded tasks of one state. */
export class Deps {
  readonly #projects: Project[];
  readonly #places = new Map<Ref, Place>();
  readonly #waitsFor = new Map<Ref, Ref[]>();
  readonly #heldBy = new Map<Ref, Ref[]>();

  constructor(state: PanelState | null) {
    this.#projects = state?.projects ?? [];
    const add = (map: Map<Ref, Ref[]>, from: Ref, to: Ref) => {
      const list = map.get(from);
      if (list) list.push(to);
      else map.set(from, [to]);
    };
    for (const project of this.#projects) {
      for (const task of project.tasks ?? []) {
        const ref = refOf(project.key, task.id);
        this.#places.set(ref, { project, task, ref });
        for (const name of task.depends_on ?? []) {
          const other = this.#resolve(project, name).ref;
          if (!other) continue;
          add(this.#waitsFor, ref, other);
          add(this.#heldBy, other, ref);
        }
      }
    }
  }

  #resolve(from: Project, name: string): { ref: Ref | null; id: string } {
    const at = name.lastIndexOf("/");
    if (at < 0) return { ref: refOf(from.key, name), id: name };
    const owner = name.slice(0, at);
    const id = name.slice(at + 1);
    const project = this.#projects.find((one) => one.name === owner || one.repo === owner);
    return { ref: project ? refOf(project.key, id) : null, id };
  }

  find(ref: Ref | null): Place | undefined {
    return ref === null ? undefined : this.#places.get(ref);
  }

  /** The task that `project` calls by this name. */
  taskOf(project: Project, name: string): Task | undefined {
    return this.find(this.#resolve(project, name).ref)?.task;
  }

  /** What holds a task in the queue now. */
  blockers(project: Project, task: Task): Blocker[] {
    return (task.waits_for ?? []).map((entry) => {
      const [, name = entry, note = ""] = /^(.*?) \(([^()]*)\)$/.exec(entry) ?? [];
      const { ref, id } = this.#resolve(project, name);
      const found = this.find(ref)?.task ?? null;
      return { name, note, id, ref, sameProject: ref === refOf(project.key, id), task: found, kind: blockerKind(found) };
    });
  }

  /** The tasks that wait for this one and have not ended. */
  held(ref: Ref): Place[] {
    return (this.#heldBy.get(ref) ?? []).flatMap((one) => this.find(one) ?? []).filter(({ task }) => !isEnded(task));
  }

  /** The task, everything it waits for and everything that waits for it, through any number of tasks. */
  related(start: Ref): Set<Ref> {
    const seen = new Set([start]);
    for (const next of [this.#waitsFor, this.#heldBy]) {
      const queue = [start];
      while (queue.length) {
        for (const ref of next.get(queue.pop()!) ?? []) {
          if (seen.has(ref)) continue;
          seen.add(ref);
          queue.push(ref);
        }
      }
    }
    return seen;
  }
}
