// What the board offers in each mode. The server only passes actions to a node: it has no sessions, files or folders.
import type { Mode } from "../../../lib/types.ts";

export interface Access {
  /** The console and the terminal of a session, and the chat of a project. */
  sessions: boolean;
  /** Groups of projects. */
  groups: boolean;
  /** Adding a project to the panel and removing it. */
  projects: boolean;
  /** Opening a folder in the file manager. */
  folders: boolean;
  /** Attaching files to a task. */
  files: boolean;
  /** Allowing protected paths. */
  paths: boolean;
  /** `fix_base` and `accept_red` for a red build of the base branch. */
  redBase: boolean;
  /** Running CI jobs and the scripts of a step again, and the output of the scripts. */
  runs: boolean;
}

export function accessOf(mode: Mode): Access {
  const local = mode === "local";
  return { sessions: local, groups: local, projects: local, folders: local, files: local, paths: local, redBase: local, runs: local };
}
