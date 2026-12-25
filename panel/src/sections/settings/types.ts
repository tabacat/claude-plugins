// Answers of the actions that only the settings use.
import type { ActionResult } from "../../lib/types.ts";

/** `get_machine_settings` */
export interface MachineSettings {
  ui_port: number;
  tick_seconds: number;
  session_open: "panel" | "terminal";
  console_keep_tabs: boolean;
  /** An older service does not have it: off. */
  console_close_finished?: boolean;
  limits_warn_percent: number;
  limits_pace_notify: boolean;
  limits_on_exhausted: "pause" | "ask";
  /** An older service does not have it: all off. */
  limits_approval?: LimitsApproval;
  /** An older service has neither of these two: the poll is on, the channel is stable. */
  claude_usage_poll?: boolean;
  update_channel?: Channel;
  opencode_key_set: boolean;
}

export type Channel = "stable" | "prerelease";

/** Provider → window → the percent of use from which its agents wait for the user. Absent: off. */
export type LimitsApproval = Record<string, Record<string, number>>;

/** GET /api/version, only on the local panel. */
export interface VersionInfo {
  build: string;
  release_url: string | null;
  channel?: Channel;
  can_update: boolean;
  /** Why it cannot update itself. */
  reason?: string;
  harnesses?: Harness[];
  /** The update that runs or has failed. */
  updating?: Updating | null;
}

export interface Updating {
  version: string;
  /** How much of `size` bytes is downloaded, or of the new package is put together. */
  percent: number;
  size: number;
  /** The differences are downloaded: the new package is put together from them; `percent` is 0 until its file grows. */
  preparing?: boolean;
  /** The new package is complete: the app closes and starts again. */
  installing?: boolean;
  error?: string | null;
}

/** A tool that has, or could have, the plugin of aiflow. */
export interface Harness {
  name: string;
  title: string;
  installed: boolean;
  plugin: boolean;
}

/** `check_update` */
export interface UpdateCheck {
  current?: string;
  latest?: string | null;
  update?: boolean;
  latest_url?: string | null;
  channel?: Channel;
}

/** `get_tools` and every action that changes the list. */
export interface ToolsAnswer extends ActionResult {
  tools: Tool[];
  /** The wizard of the first run is done. */
  setup_done?: boolean;
}

export interface Tool {
  id: string;
  name: string;
  /** Two letters for the tile. */
  abbr: string;
  custom: boolean;
  enabled: boolean;
  state: "ok" | "login" | "missing" | "off" | "error";
  why: string;
  version?: string | null;
  path?: string | null;
  login?: string | null;
  /** The command that installs it. */
  install?: string | null;
  error?: string | null;
  models: string[];
  models_at?: string | null;
  models_error?: string | null;
  plugin?: ToolPlugin | null;
  efforts?: string[] | null;
  /** It can run a session, not only answer once. */
  session: boolean;
  /** It can be the reviewer; an older service does not say. */
  reviews?: boolean;
  used_by: { project: string | null; role: string }[];
  /** Only for a CLI that the user added. */
  run?: string;
  models_command?: string | null;
  resume?: string | null;
}

export interface ToolPlugin {
  installed: boolean;
  version?: string | null;
  latest?: string | null;
}
