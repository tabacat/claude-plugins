import { chmodSync, unlinkSync } from "node:fs";
import net from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";

/** The version of the command channel; the client says it in `hello`. */
export const ChannelProtocol = 1;

export type Command =
  | { cmd: "hello"; protocol: number; token: string }
  /** `edits`: a correction of the message of this stopped turn; refused (`busy: true`) unless the turn is still the last. */
  | { cmd: "send"; text: string; source?: "queue" | "panel" | "answer"; edits?: { turn: number } }
  | { cmd: "answer"; ask_id: string; reply: string | string[]; text?: string }
  | { cmd: "unsend"; id: string }
  | { cmd: "interrupt" }
  /** `if_idle`: refused (`busy: true`) while the agent works. `why`: the text of the `holder_end` line. */
  | { cmd: "close"; if_idle?: boolean; why?: string }
  | { cmd: "status" }
  | { cmd: "window"; tokens: number };

export type Reply = { ok: boolean; error?: string; [key: string]: unknown };

/** The channel's address: a named pipe on Windows, a Unix socket elsewhere. */
export function channelPath(sid: string): string {
  if (process.platform === "win32") {
    return `\\\\.\\pipe\\aiflow-holder-${sid}`;
  }
  return join(process.env.XDG_RUNTIME_DIR || tmpdir(), `aiflow-holder-${sid}.sock`);
}

/**
 * The holder's command channel: JSON lines, one reply line per command. The first command is `hello` with the
 * protocol and the token from the record (only the user who can read the record knows it).
 */
export class Channel {
  private server: net.Server | null = null;

  constructor(
    readonly path: string,
    readonly token: string,
    readonly handle: (command: Command) => Promise<Reply>,
  ) {}

  listen(): Promise<void> {
    if (process.platform !== "win32") {
      try {
        unlinkSync(this.path);
      } catch {
        // no stale socket
      }
    }
    const server = net.createServer((socket) => this.serve(socket));
    this.server = server;
    return new Promise((resolve, reject) => {
      server.once("error", reject);
      server.listen(this.path, () => {
        if (process.platform !== "win32") {
          try {
            chmodSync(this.path, 0o600);
          } catch {
            // the token still guards it
          }
        }
        resolve();
      });
    });
  }

  close(): void {
    this.server?.close();
    this.server = null;
    if (process.platform !== "win32") {
      try {
        unlinkSync(this.path);
      } catch {
        // gone
      }
    }
  }

  private serve(socket: net.Socket): void {
    let greeted = false;
    let buffer = "";
    let chain = Promise.resolve();
    socket.setEncoding("utf8");
    socket.on("error", () => socket.destroy());
    socket.on("data", (chunk: string) => {
      buffer += chunk;
      let nl = buffer.indexOf("\n");
      while (nl >= 0) {
        const line = buffer.slice(0, nl).trim();
        buffer = buffer.slice(nl + 1);
        nl = buffer.indexOf("\n");
        if (!line) {
          continue;
        }
        chain = chain.then(async () => {
          let reply: Reply;
          try {
            const command = JSON.parse(line) as Command;
            if (command.cmd === "hello") {
              greeted = command.token === this.token && command.protocol === ChannelProtocol;
              reply = greeted
                ? { ok: true, protocol: ChannelProtocol }
                : { ok: false, error: `bad hello: protocol ${ChannelProtocol} and the record's token are needed` };
            } else if (!greeted) {
              reply = { ok: false, error: "hello first" };
            } else {
              reply = await this.handle(command);
            }
          } catch (e) {
            reply = { ok: false, error: e instanceof Error ? e.message : String(e) };
          }
          if (!socket.destroyed) {
            socket.write(`${JSON.stringify(reply)}\n`);
          }
        });
      }
    });
  }
}
