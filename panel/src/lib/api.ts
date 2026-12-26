// Requests to the backend. The transport is `fetch`, or a fake one in stories and tests.
import { T } from "./lang.svelte.ts";
import { toast, toastError } from "../kit/toast.svelte.ts";
import type { ActionRequest, ActionResult, AnyActionRequest, Command, ErrorBody, Mode, PanelState, SessionRequest, WaitAnswer } from "./types.ts";

const COMMAND_POLL_MS = 2000;
const STATE_LIMIT_MS = 60_000;

export class ApiError extends Error {
  /** 0: the panel itself gave up, there is no answer. */
  readonly status: number;
  readonly data: ErrorBody;
  /** The user already sees what happened: show nothing more. */
  readonly silent: boolean;
  constructor(message: string, status: number, data: ErrorBody = {}, silent = false) {
    super(message);
    this.status = status;
    this.data = data;
    this.silent = silent;
  }
}

export const isSilent = (error: unknown): boolean => error instanceof ApiError && error.silent;

/** Tells the user that an action did not work. */
export function toastFailure(error: unknown): void {
  if (!isSilent(error)) toastError(T("Не получилось: ", "Failed: ") + (error as Error).message);
}

export interface ApiOptions {
  mode: Mode;
  token: string;
  transport: typeof fetch;
  /** 401 on the server: the sign-in has ended. */
  onSignedOut: () => void;
  /** 403 on the local panel: the token is from a service that no longer runs. */
  onStaleToken: () => void;
}

type Method = "GET" | "POST" | "PUT" | "DELETE";

interface Answer<R> {
  status: number;
  data: R;
}

export class Api {
  readonly #options: ApiOptions;
  constructor(options: ApiOptions) {
    this.#options = options;
  }

  #init(method: Method, body: unknown): RequestInit {
    const headers: Record<string, string> = { "X-Aiflow-Token": this.#options.token };
    if (method === "GET") return { method, headers, cache: "no-store" };
    headers["Content-Type"] = "application/json";
    return { method, headers, cache: "no-store", body: JSON.stringify(body ?? {}) };
  }

  async request<R>(method: Method, path: string, body?: unknown, signal?: AbortSignal): Promise<Answer<R>> {
    const { transport, mode, onSignedOut, onStaleToken } = this.#options;
    const answer = await transport(path, { ...this.#init(method, body), ...(signal ? { signal } : {}) });
    if (answer.status === 401 && mode === "server") {
      onSignedOut();
      throw new ApiError(T("Нужен вход", "Sign-in needed"), 401, {}, true);
    }
    if (answer.status === 403 && mode === "local") {
      onStaleToken();
      throw new ApiError("forbidden", 403, {}, true);
    }
    const data = ((await answer.json().catch(() => null)) ?? {}) as R & ErrorBody;
    if (!answer.ok) throw new ApiError(data.message || data.error || answer.statusText || String(answer.status), answer.status, data);
    return { status: answer.status, data };
  }

  readonly get = async <R>(path: string): Promise<R> => (await this.request<R>("GET", path)).data;
  readonly post = async <R>(path: string, body?: unknown): Promise<R> => (await this.request<R>("POST", path, body)).data;

  /**
   * Nobody waits for the answer, so no failure of it changes the page, a stale token neither. `leaving`: the page closes
   * right now, and the browser has to finish the request without it.
   */
  send(method: "POST" | "DELETE", path: string, body?: unknown, leaving = false): void {
    this.#options.transport(path, { ...this.#init(method, body), ...(leaving ? { keepalive: true } : {}) }).catch(() => undefined);
  }

  /** The time limit: the store waits for this answer before it asks again, so a request that hangs must end. */
  readonly state = async (): Promise<PanelState> =>
    (await this.request<PanelState>("GET", "/api/state", undefined, AbortSignal.timeout(STATE_LIMIT_MS))).data;

  /** Answers when the queue has changed since `gen`. Its failures say nothing to the user: the poll of the state does. */
  async wait(gen: number | null, signal: AbortSignal): Promise<number> {
    const answer = await this.#options.transport(gen === null ? "/api/wait" : `/api/wait?gen=${gen}`, { cache: "no-store", signal });
    if (!answer.ok) throw new ApiError(answer.statusText, answer.status);
    return ((await answer.json()) as WaitAnswer).gen;
  }

  /**
   * An action. The server only queues it for the project's node (202): the result then is the result of the command.
   * `queued` runs when that wait starts.
   */
  async action<R extends object = ActionResult>(request: ActionRequest | SessionRequest | AnyActionRequest, queued?: () => void): Promise<R> {
    const { status, data } = await this.request<R & ActionResult>("POST", "/api/action", request);
    if (status !== 202 || !data.queued || !data.command) return data;
    queued?.();
    return (await this.#commandResult(data.command)) as R;
  }

  async #commandResult(id: string): Promise<ActionResult> {
    toast(T("Команда в очереди", "Command queued"));
    let delivered = false;
    for (;;) {
      await new Promise((resolve) => setTimeout(resolve, COMMAND_POLL_MS));
      let command: Command;
      try {
        command = await this.get<Command>(`/api/commands/${encodeURIComponent(id)}`);
      } catch (error) {
        if (error instanceof ApiError) throw error;
        continue; // no connection: the command goes on without us
      }
      const result = command.result;
      if (command.status === "expired") throw new ApiError(T("нода не забрала команду", "the node did not pick up the command"), 0);
      if (command.status === "failed" || (command.status === "done" && result?.ok === false))
        throw new ApiError(result?.data?.message || result?.error || T("команда не выполнена", "the command failed"), 0, result?.data ?? {});
      if (command.status === "done") return result?.data ?? {};
      if (command.status === "delivered" && !delivered) {
        delivered = true;
        toast(T("Команда доставлена", "Command delivered"));
      }
    }
  }
}
