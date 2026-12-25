// `get_project_config`, `get_default_config` and the answers of their `set_…`: the service describes every option.
import type { Tool } from "../settings/index.ts";

export interface ConfigAnswer {
  /** The file that holds the values. */
  file: string;
  mode?: string;
  sections: ConfigSection[];
  /** Id and label. */
  claude_models: [string, string][];
  efforts: string[];
  options: { key: string; value: unknown; default: unknown; is_set: boolean }[];
  /** An older node has no lists of models, the server has no list of tools. */
  models?: {
    opencode?: string[];
    opencode_error?: string;
    /** The list of opencode is old or not there: a request without `cached` waits for a new one. */
    loading?: boolean;
    tools?: RoleTool[];
    /** The tools are those of an old look: `get_tools` looks again. */
    tools_old?: boolean;
  };
}

export interface ConfigSection {
  id: string;
  title: string;
  intro: string;
  fields: ConfigField[];
  /** A section whose fields go in titled groups; the answer of an older node has none. */
  groups?: { id: string; title: string }[];
}

export interface ConfigField {
  label: string;
  hint: string;
  kind: "controls" | "role" | "list" | "folders" | (string & {});
  controls: Control[];
  /** Not among the defaults for all projects. */
  project_only?: boolean;
  /** The group of its section. */
  group?: string;
}

export interface Control {
  key: string;
  kind: "seg" | "num" | "text" | "bool" | "list" | "model" | "tool" | "folders" | "effort" | (string & {});
  choices?: { value: unknown; label: string }[];
  min?: number;
  unit?: string;
  mono?: boolean;
  width?: number;
  placeholder?: string;
  max?: number;
  /** A caption for one of several controls. */
  cap?: string;
  /** What an empty list means. */
  empty?: string;
  /** A model or an effort: the option with its tool. */
  tool_key?: string;
  required?: boolean;
  /** A tool: the role needs one that can run sessions. */
  session?: boolean;
}

export type RoleTool = Pick<Tool, "id" | "name" | "state" | "why" | "models" | "session"> &
  Partial<Pick<Tool, "models_at" | "models_error" | "efforts" | "reviews" | "custom">>;

/** A folder outside of the repository, as the config file has it. */
export interface Folder {
  path: string;
  label: string;
  description: string;
  access: "read" | "write";
  roles: FolderRole[];
}

export type FolderRole = "planner" | "designer" | "worker" | "reviewer";
