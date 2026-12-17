// The command line of aiflow-desktop.exe. aiflow starts the shell with
//   --url=<panel address> --aiflow-exe=<path> --home=<aiflow home>
// A second instance gets the same flags through `second-instance`. Chromium may add its own switches to the command
// line, so each flag is searched by its name, never by its position.

export interface ShellArgs {
  /** The panel address (`http://127.0.0.1:<port>/…`, may carry `#…`); undefined when missing or not a local address. */
  url?: string;
  /** The aiflow.exe that started the shell. */
  aiflowExe?: string;
  /** The aiflow home: Electron userData is `<home>\desktop`. */
  home?: string;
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

export function parseArgs(argv: readonly string[]): ShellArgs {
  return {
    url: panelUrl(flag(argv, "url")),
    aiflowExe: flag(argv, "aiflow-exe"),
    home: flag(argv, "home"),
  };
}
