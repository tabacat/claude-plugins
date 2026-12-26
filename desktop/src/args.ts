// The command line of aiflow-desktop.exe. aiflow starts the shell with
//   --url=<panel address> --aiflow-exe=<path> --home=<aiflow home>
// and an item of the jump list (./jumplist) with --home and one of
//   --project=<key>   the coordinator chat of the project
//   --add-project     the "Add project" window
// A check of the shell by a script adds --background: its windows are invisible and do not take the focus.
// A second instance gets the same flags through `second-instance`. Chromium may add its own switches to the command
// line, so each flag is searched by its name, never by its position.

export interface ShellArgs {
  /** The panel address (`http://127.0.0.1:<port>/…`, may carry `#…`); undefined when missing or not a local address. */
  url?: string;
  /** The aiflow.exe that started the shell. */
  aiflowExe?: string;
  /** The aiflow home: Electron userData is `<home>\desktop`. */
  home?: string;
  /** The key of the project whose coordinator chat to open. */
  project?: string;
  addProject: boolean;
  /** The windows work but are invisible: a check does not cover the screen of the user. */
  background: boolean;
}

const LOCAL_HOSTS = new Set(["127.0.0.1", "localhost", "[::1]"]);

function flag(argv: readonly string[], name: string): string | undefined {
  const prefix = `--${name}=`;
  for (const arg of argv) {
    if (arg.startsWith(prefix)) {
      const value = arg.slice(prefix.length).trim();
      return value.length > 0 ? value : undefined;
    }
  }
  return undefined;
}

/** The panel address when it is a local http address, else undefined. */
export function panelUrl(value: string | undefined): string | undefined {
  if (!value) return undefined;
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    return undefined;
  }
  return url.protocol === "http:" && LOCAL_HOSTS.has(url.hostname) ? url.href : undefined;
}

/** The key of a project of aiflow: 10 hex digits. */
export function isProjectKey(value: unknown): value is string {
  return typeof value === "string" && /^[0-9a-f]{10}$/.test(value);
}

export function parseArgs(argv: readonly string[]): ShellArgs {
  const project = flag(argv, "project");
  return {
    url: panelUrl(flag(argv, "url")),
    aiflowExe: flag(argv, "aiflow-exe"),
    home: flag(argv, "home"),
    project: isProjectKey(project) ? project : undefined,
    addProject: argv.includes("--add-project"),
    background: argv.includes("--background"),
  };
}

/** The `#…` of the panel that an item of the jump list opens; undefined: the arguments are not of an item. */
export function panelLink({ project, addProject }: ShellArgs): string | undefined {
  if (project) return `#chat=1&project=${project}`;
  return addProject ? "#add-project=1" : undefined;
}
