// Example data and a panel without a backend, for stories and tests.
import type { Channel, Connections, Socket } from "../lib/connections.ts";
import { lang } from "../lib/lang.svelte.ts";
import { Panel, type PanelOptions } from "../lib/panel.svelte.ts";
import type { Mode, PanelState, ProjectNode } from "../lib/types.ts";
import type { History } from "../sections/console/chat/types.ts";
import * as answers from "./answers.ts";
import board from "./board.ts";
import chat from "./chat.ts";
import { FakeConnections, FakeLive } from "./connections.ts";
import consoleState from "./console.ts";
import goal from "./goal.ts";
import goaldeciding from "./goaldeciding.ts";
import goalhuman from "./goalhuman.ts";
import goalout from "./goalout.ts";
import goalreached from "./goalreached.ts";
import noprojects from "./noprojects.ts";
import rows from "./rows.ts";

const CAPTURED = { board, console: consoleState, noprojects, rows, goal, goalhuman, goalout, goaldeciding, goalreached };
export type FixtureName = keyof typeof CAPTURED;

/** The second node has been off for three hours. */
const NODES = (): ProjectNode[] => [
  { id: "n1", name: "office", online: true, last_seen: new Date().toISOString(), plugin_version: "3.4.0" },
  { id: "n2", name: "laptop", online: false, last_seen: new Date(Date.now() - 3 * 3_600_000).toISOString(), plugin_version: "3.3.2" },
];

/** A copy whose dates are as far from the present as they were from the moment of the capture. */
function moveDates<V>(value: V, by: number): V {
  if (typeof value === "string" && /^\d{4}-\d\d-\d\dT[\d:.]+(?:Z|[+-]\d\d:\d\d)$/.test(value)) return new Date(Date.parse(value) + by).toISOString() as V;
  if (Array.isArray(value)) return value.map((item) => moveDates(item, by)) as V;
  if (value && typeof value === "object") return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, moveDates(item, by)])) as V;
  return value;
}

/** A captured state as if it came now. The demo has no server: its state is the local one without the local parts. */
export function fixture(name: FixtureName, mode: Mode = "local"): PanelState {
  const captured = CAPTURED[name];
  const state = moveDates(captured, Date.now() - Date.parse(captured.now));
  state.lang = lang();
  if (mode === "local") return state;
  delete state.node;
  delete state.limits;
  delete state.project_groups;
  const nodes = NODES();
  state.projects.forEach((project, index) => {
    project.node = nodes[index % nodes.length]!;
    project.key = `${project.node.id}/${project.key}`;
    delete project.root;
  });
  return state;
}

/** A captured answer of a route or an action of one page, as if it came now. */
export function answer<N extends Exclude<keyof typeof answers, "capturedAt">>(name: N): (typeof answers)[N] {
  return moveDates(answers[name], Date.now() - Date.parse(answers.capturedAt));
}

/** The history of the chat of the state "console", as if it came now. */
export const chatFixture = (): History => moveDates(chat, Date.now() - Date.parse(chat.events.at(-1)!.at));

type Reply = Response | object;
export type Routes = Record<string, (request: { url: string; body: unknown }) => Reply | Promise<Reply>>;

export const json = (data: unknown, status = 200): Response => new Response(JSON.stringify(data), { status });

/** `fetch` that answers from `routes` ("GET /api/state", or "GET /api/session/*" for all paths below), with 404 for the rest. */
export function fakeTransport(routes: Routes): typeof fetch {
  return async (input, init) => {
    const url = String(input);
    const route = `${init?.method ?? "GET"} ${url.split("?")[0]}`;
    const reply = routes[route] ?? Object.entries(routes).find(([key]) => key.endsWith("/*") && route.startsWith(key.slice(0, -1)))?.[1];
    if (reply) {
      const answer = await reply({ url, body: typeof init?.body === "string" ? JSON.parse(init.body) : undefined });
      return answer instanceof Response ? answer : json(answer);
    }
    return json({ error: `no route ${route}` }, 404);
  };
}

/** The route of all actions: `handlers` answer by the name of the action, and `sent` keeps the requests. */
export function fakeActions(handlers: Record<string, (request: Record<string, unknown>) => Reply | Promise<Reply>>, sent: Record<string, unknown>[] = []): Routes {
  return {
    "POST /api/action": ({ body }) => {
      const request = body as Record<string, unknown>;
      sent.push(request);
      const handler = handlers[String(request.action)];
      return handler ? handler(request) : json({ error: `no action ${String(request.action)}` }, 400);
    },
  };
}

/** Connections where nothing ever comes: a story or a test gives its own for those that it needs. */
const silent: Connections = {
  socket: (): Socket => ({ send: () => undefined, close: () => undefined }),
  channel: (): Channel => ({ post: () => undefined, close: () => undefined }),
};

/** The socket of the page (`/api/live`) is always a fake one, over `GET /api/state` of the transport of this panel. */
export function fakePanel(routes: Routes, { connections, transport = fakeTransport(routes), ...options }: Partial<PanelOptions> = {}): Panel {
  const given = { ...silent, ...connections };
  const live = connections instanceof FakeConnections ? connections.live : new FakeLive();
  live.transport = transport;
  const socket: Connections["socket"] = (path, listener) => (path.startsWith("/api/live?") ? live.socket(path, listener) : given.socket(path, listener));
  return new Panel({ mode: "local", token: "token", reload: () => undefined, transport, connections: { ...given, socket }, ...options });
}
